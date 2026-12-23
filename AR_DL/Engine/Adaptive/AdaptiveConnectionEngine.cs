using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using AR_DL.Models;

namespace AR_DL.Engine.Adaptive;

public sealed record AdaptiveDecision(
    int RecommendedConnections,
    bool ShouldScaleUp,
    bool ShouldScaleDown,
    bool IsLockedOptimal,
    string Reason);

/// <summary>
/// Probes remote servers for HTTP Range / ETag / Last-Modified capabilities and dynamically
/// tunes connection concurrency (1..32) in Auto mode based on real-time marginal throughput gain
/// and server throttling signals.
/// </summary>
public sealed class AdaptiveConnectionEngine
{
    public const int MinAutoConnections = 1;
    public const int MaxAutoConnections = 32;
    public const long MinBytesPerSegment = 256 * 1024; // 256 KB floor so small files don't waste TCP handshakes

    private static readonly int[] ScaleLadder = [1, 4, 8, 12, 16, 24, 32];

    private readonly ConnectionMode _mode;
    private readonly bool _supportsRange;
    private readonly long _totalBytes;

    private int _currentTarget;
    private int _bestConnectionCount;
    private double _bestThroughput;
    private double _previousWindowThroughput;
    private int _consecutiveDegradations;
    private int _throttleHits;
    private bool _lockedOptimal;
    private DateTime _lastAdjustmentUtc = DateTime.UtcNow;

    public int CurrentTarget => _currentTarget;
    public int BestObservedConnections => _bestConnectionCount;
    public bool IsLockedOptimal => _lockedOptimal;

    /// <summary>
    /// Called when a new internet-verified network adapter joins mid-download (hot-plug).
    /// Unlocks adaptive tuning and expands target workers so the new NIC immediately steals
    /// segments and aggregates bandwidth without pausing the download.
    /// </summary>
    public int NotifyNewNetworkJoined(int activeNetworkCount)
    {
        if (!_supportsRange || _totalBytes <= 0)
            return _currentTarget;

        int maxBySize = (int)Math.Clamp(_totalBytes / MinBytesPerSegment, 1, MaxAutoConnections);
        int extraSlots = Math.Max(2, 4);
        int boosted = Math.Min(MaxAutoConnections, Math.Min(maxBySize, _currentTarget + extraSlots));
        if (boosted > _currentTarget)
        {
            _currentTarget = boosted;
            _lockedOptimal = false;
            _previousWindowThroughput = 0; // Re-baseline throughput with the new combined bandwidth
            _lastAdjustmentUtc = DateTime.UtcNow;
        }
        return _currentTarget;
    }

    public AdaptiveConnectionEngine(
        ConnectionMode mode,
        bool supportsRange,
        long totalBytes,
        int activeNetworkCount = 1)
    {
        _mode = mode;
        _supportsRange = supportsRange;
        _totalBytes = totalBytes;

        _currentTarget = ComputeInitialConnections(mode, supportsRange, totalBytes, activeNetworkCount);
        _bestConnectionCount = _currentTarget;
    }

    public static int ComputeInitialConnections(
        ConnectionMode mode,
        bool supportsRange,
        long totalBytes,
        int activeNetworkCount = 1)
    {
        if (!supportsRange || totalBytes <= 0)
            return 1;

        int maxSensibleBySize = (int)Math.Clamp(totalBytes / MinBytesPerSegment, 1, MaxAutoConnections);

        int desired = mode switch
        {
            ConnectionMode.Fixed8 => 8,
            ConnectionMode.Fixed16 => 16,
            ConnectionMode.Fixed24 => 24,
            ConnectionMode.Fixed32 => 32,
            ConnectionMode.Auto => activeNetworkCount > 1
                ? Math.Min(16, Math.Max(8, activeNetworkCount * 6))
                : 8,
            _ => 8
        };

        return Math.Clamp(Math.Min(desired, maxSensibleBySize), 1, MaxAutoConnections);
    }

    /// <summary>
    /// Evaluates real throughput over a sliding window and decides whether to scale connections
    /// up, hold/lock at optimum, or back off due to server congestion or rate limiting.
    /// </summary>
    public AdaptiveDecision EvaluateWindow(
        double aggregateBytesPerSec,
        int activeConnections,
        long remainingBytes,
        int recentThrottleErrors)
    {
        if (!_supportsRange || _totalBytes <= 0)
        {
            _currentTarget = 1;
            _lockedOptimal = true;
            return new AdaptiveDecision(1, false, false, true, "سرور از HTTP Range پشتیبانی نمی‌کند (تک‌کانکشنه)");
        }

        // Fixed mode still protects against severe server throttling (HTTP 429/503), otherwise respects user choice
        if (_mode != ConnectionMode.Auto)
        {
            if (recentThrottleErrors >= 3 && _currentTarget > 1)
            {
                _currentTarget = Math.Max(1, _currentTarget / 2);
                return new AdaptiveDecision(_currentTarget, false, true, false,
                    $"محدودیت سرور شناسایی شد؛ کاهش موقت به {_currentTarget} کانکشن");
            }

            return new AdaptiveDecision(_currentTarget, false, false, true,
                $"حالت ثابت: {_currentTarget} کانکشن فعال");
        }

        var now = DateTime.UtcNow;
        if ((now - _lastAdjustmentUtc).TotalSeconds < 2.2)
        {
            return new AdaptiveDecision(_currentTarget, false, false, _lockedOptimal,
                _lockedOptimal
                    ? $"بهینه تثبیت‌شده روی {_currentTarget} کانکشن"
                    : $"در حال ارزیابی {_currentTarget} کانکشن...");
        }

        // 1. Server throttling / rate limit protection
        if (recentThrottleErrors > 0)
        {
            _throttleHits += recentThrottleErrors;
            _lastAdjustmentUtc = now;
            int reduced = _throttleHits >= 4 ? 1 : Math.Max(1, _currentTarget / 2);
            _currentTarget = reduced;
            _lockedOptimal = _throttleHits >= 4;
            return new AdaptiveDecision(_currentTarget, false, true, _lockedOptimal,
                reduced == 1
                    ? "محدودیت شدید سرور؛ بازگشت ایمن به حالت تک‌کانکشنه"
                    : $"پاسخ محدودکننده سرور (429/503)؛ کاهش هوشمند به {reduced} کانکشن");
        }

        // 2. Track global best observed throughput
        if (aggregateBytesPerSec > _bestThroughput * 1.03)
        {
            _bestThroughput = aggregateBytesPerSec;
            _bestConnectionCount = Math.Max(1, activeConnections > 0 ? activeConnections : _currentTarget);
        }

        if (_lockedOptimal)
        {
            return new AdaptiveDecision(_currentTarget, false, false, true,
                $"بهینه روی {_currentTarget} کانکشن (رکورد {FormatHelper.FormatSpeed(_bestThroughput)})");
        }

        // 3. Don't scale up near end of file
        if (remainingBytes < _currentTarget * MinBytesPerSegment * 2)
        {
            _lockedOptimal = true;
            return new AdaptiveDecision(_currentTarget, false, false, true,
                $"تکمیل بخش‌های پایانی با {_currentTarget} کانکشن");
        }

        // 4. First baseline measurement
        if (_previousWindowThroughput <= 1.0)
        {
            _previousWindowThroughput = aggregateBytesPerSec;
            _lastAdjustmentUtc = now;
            int nextUp = GetNextLadderStep(_currentTarget, up: true);
            if (nextUp > _currentTarget)
            {
                _currentTarget = nextUp;
                return new AdaptiveDecision(_currentTarget, true, false, false,
                    $"تست افزایش هوشمند به {_currentTarget} کانکشن برای حداکثر سرعت");
            }
            return new AdaptiveDecision(_currentTarget, false, false, false,
                $"پایش سرعت پایه ({FormatHelper.FormatSpeed(aggregateBytesPerSec)})");
        }

        double ratio = aggregateBytesPerSec / Math.Max(1.0, _previousWindowThroughput);
        _lastAdjustmentUtc = now;

        // 5. Meaningful speed gain (>= 8%) -> try stepping up further toward 32
        if (ratio >= 1.08 && _currentTarget < MaxAutoConnections)
        {
            _consecutiveDegradations = 0;
            _previousWindowThroughput = aggregateBytesPerSec;
            int nextUp = GetNextLadderStep(_currentTarget, up: true);
            if (nextUp > _currentTarget)
            {
                _currentTarget = nextUp;
                int gainPct = (int)Math.Round((ratio - 1.0) * 100);
                return new AdaptiveDecision(_currentTarget, true, false, false,
                    $"افزایش سرعت (+{gainPct}%)؛ ارتقا به {_currentTarget} کانکشن");
            }
        }

        // 6. Speed dropped significantly (> 10%) after adding connections -> step back & lock optimal
        if (ratio < 0.90)
        {
            _consecutiveDegradations++;
            int rollback = Math.Clamp(_bestConnectionCount, 1, GetNextLadderStep(_currentTarget, up: false));
            _currentTarget = rollback;
            if (_consecutiveDegradations >= 2)
            {
                _lockedOptimal = true;
            }
            _previousWindowThroughput = aggregateBytesPerSec;
            return new AdaptiveDecision(_currentTarget, false, true, _lockedOptimal,
                $"جلوگیری از افت سرعت؛ بازگشت به {_currentTarget} کانکشن بهینه");
        }

        // 7. Marginal gain plateaued (< 8% gain) -> lock at current optimum to avoid wasted sockets
        _lockedOptimal = true;
        _previousWindowThroughput = aggregateBytesPerSec;
        return new AdaptiveDecision(_currentTarget, false, false, true,
            $"تثبیت هوشمند روی {_currentTarget} کانکشن (حداکثر راندمان)");
    }

    private static int GetNextLadderStep(int current, bool up)
    {
        if (up)
        {
            foreach (var step in ScaleLadder)
            {
                if (step > current) return step;
            }
            return MaxAutoConnections;
        }

        for (int i = ScaleLadder.Length - 1; i >= 0; i--)
        {
            if (ScaleLadder[i] < current) return ScaleLadder[i];
        }
        return MinAutoConnections;
    }

    /// <summary>
    /// Probes URL metadata reliably: tries Range GET (bytes=0-0) when HEAD lacks Accept-Ranges or fails,
    /// extracting Content-Length, Accept-Ranges, ETag, Last-Modified, and exact server filename.
    /// </summary>
    public static async Task<ProbeResult> ProbeUrlAsync(
        HttpClient client,
        string url,
        string? userAgent,
        string? referer,
        CancellationToken ct = default,
        string? cookieHeader = null)
    {
        var result = new ProbeResult { FinalUrl = url };

        try
        {
            // Step 1: Lightweight HEAD probe first
            using var headReq = CreateBaseRequest(HttpMethod.Head, url, userAgent, referer, cookieHeader);
            using var headResp = await client.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

            result.HttpStatusCode = (int)headResp.StatusCode;
            if (headResp.RequestMessage?.RequestUri is not null)
                result.FinalUrl = headResp.RequestMessage.RequestUri.ToString();

            if (headResp.IsSuccessStatusCode)
            {
                ExtractHeaders(headResp, result);
                if (headResp.Headers.AcceptRanges.Any(r => r.Equals("bytes", StringComparison.OrdinalIgnoreCase)))
                {
                    result.SupportsRange = true;
                }
            }

            // Step 2: Confirm Range capability with minimal 1-byte Range GET if needed
            // (Many servers/CDNs omit Accept-Ranges on HEAD or reject HEAD with 403/405)
            if (!headResp.IsSuccessStatusCode || !result.SupportsRange || result.ContentLength <= 0)
            {
                using var rangeReq = CreateBaseRequest(HttpMethod.Get, result.FinalUrl, userAgent, referer, cookieHeader);
                rangeReq.Headers.Range = new RangeHeaderValue(0, 0);

                using var rangeResp = await client.SendAsync(rangeReq, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);

                result.HttpStatusCode = (int)rangeResp.StatusCode;
                if (rangeResp.RequestMessage?.RequestUri is not null)
                    result.FinalUrl = rangeResp.RequestMessage.RequestUri.ToString();

                if (rangeResp.StatusCode == HttpStatusCode.PartialContent)
                {
                    result.SupportsRange = true;
                    ExtractHeaders(rangeResp, result);
                    if (rangeResp.Content.Headers.ContentRange?.Length is long totalLen && totalLen > 0)
                    {
                        result.ContentLength = totalLen;
                    }
                    result.Success = true;
                    return result;
                }

                if (rangeResp.IsSuccessStatusCode)
                {
                    // Server returned 200 OK instead of 206 -> no byte-range support
                    result.SupportsRange = false;
                    ExtractHeaders(rangeResp, result);
                    result.Success = true;
                    return result;
                }

                // Some servers reject Range header altogether (416 on empty file, or 400)
                if (headResp.IsSuccessStatusCode)
                {
                    result.Success = true;
                    return result;
                }

                result.Success = false;
                result.ErrorMessage = $"پاسخ ناموفق سرور: HTTP {(int)rangeResp.StatusCode} ({rangeResp.ReasonPhrase})";
                return result;
            }

            result.Success = true;
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result.Success = false;
            result.ErrorMessage = ex.Message;
            return result;
        }
    }

    private static HttpRequestMessage CreateBaseRequest(
        HttpMethod method,
        string url,
        string? userAgent,
        string? referer,
        string? cookieHeader = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.TryAddWithoutValidation("Accept", "*/*");
        req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        if (!string.IsNullOrWhiteSpace(userAgent))
            req.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        if (!string.IsNullOrWhiteSpace(referer))
            req.Headers.TryAddWithoutValidation("Referer", referer);
        if (!string.IsNullOrWhiteSpace(cookieHeader))
            req.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
        return req;
    }

    private static void ExtractHeaders(HttpResponseMessage response, ProbeResult result)
    {
        if (response.Content.Headers.ContentRange?.Length is long crLen && crLen > 0)
            result.ContentLength = crLen;
        else if (response.Content.Headers.ContentLength is long cLen && cLen > 0 && result.ContentLength <= 0)
            result.ContentLength = cLen;

        if (response.Headers.ETag is not null)
            result.ETag = response.Headers.ETag.ToString();

        if (response.Content.Headers.LastModified is DateTimeOffset lm)
            result.LastModified = lm.ToString("R");

        if (response.Content.Headers.ContentType?.MediaType is string mediaType)
            result.ContentType = mediaType;

        // Determine cleanest filename
        string? headerName = response.Content.Headers.ContentDisposition?.FileNameStar
                             ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"');
        if (!string.IsNullOrWhiteSpace(headerName))
        {
            result.SuggestedFileName = FormatHelper.SanitizeFileName(headerName);
        }
        else if (Uri.TryCreate(result.FinalUrl, UriKind.Absolute, out var uri))
        {
            var lastSegment = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
            if (!string.IsNullOrWhiteSpace(lastSegment))
                result.SuggestedFileName = FormatHelper.SanitizeFileName(lastSegment);
        }
    }
}
