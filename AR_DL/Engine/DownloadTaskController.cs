using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using AR_DL.Data;
using AR_DL.Engine.Adaptive;
using AR_DL.Engine.Integrity;
using AR_DL.Engine.Network;
using AR_DL.Models;

namespace AR_DL.Engine;

/// <summary>
/// Orchestrates a single active download with:
/// - Metadata probing & ETag/Last-Modified version validation
/// - Adaptive Connection Engine (Auto / 8 / 16 / 24 / 32 + automatic 1-conn fallback)
/// - Multi-NIC segment dispatch across active Windows adapters (Ethernet + Wi-Fi + etc.)
/// - Dynamic Work Stealing when faster connections/NICs finish early
/// - Independent per-segment temp files + SQLite WAL persistence + SHA-256 verified assembly
/// </summary>
public sealed class DownloadTaskController : IDisposable
{
    private readonly DownloadItem _item;
    private readonly AppSettings _settings;
    private readonly DownloadDatabase _database;
    private readonly NetworkManager _networkManager;
    private readonly SegmentManager _segmentManager;
    private readonly FileIntegrityService _integrityService;

    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<string> _telemetryLog = new();
    private readonly object _workersLock = new();
    private readonly List<Task> _workerTasks = [];

    private AdaptiveConnectionEngine? _adaptiveEngine;
    private CancellationTokenSource? _workersAbortCts;
    private volatile bool _versionAborted;
    private volatile bool _diskFullAborted;
    private string? _diskFullMessage;
    private int _activeWorkerCount;
    private int _recentThrottleErrors;
    private long _totalWindowBytes;
    private long _speedBucketBytes;
    private long _speedBucketTimestamp;
    private Task? _runTask;
    private bool _disposed;

    private const int SeamOverlapBytes = 4096;
    private const int MaxSelfHealCycles = 2;

    public DownloadItem Item => _item;
    public bool IsRunning => _runTask is not null && !_runTask.IsCompleted;
    public bool IsPauseRequested => _cts.IsCancellationRequested;

    public async Task WaitForStopAsync(TimeSpan timeout)
    {
        var task = _runTask;
        if (task is null || task.IsCompleted) return;
        try
        {
            await task.WaitAsync(timeout).ConfigureAwait(false);
        }
        catch { /* timed out or faulted */ }
    }

    public event Action<DownloadItem>? ProgressUpdated;
    public event Action<DownloadItem, string>? TelemetryLogged;
    public event Action<DownloadItem, string, string, bool>? UserAlertRaised;

    public DownloadTaskController(
        DownloadItem item,
        AppSettings settings,
        DownloadDatabase database,
        NetworkManager networkManager,
        SegmentManager segmentManager,
        FileIntegrityService integrityService)
    {
        _item = item;
        _settings = settings;
        _database = database;
        _networkManager = networkManager;
        _segmentManager = segmentManager;
        _integrityService = integrityService;
        _speedBucketTimestamp = Stopwatch.GetTimestamp();
    }

    public IReadOnlyList<string> GetTelemetryLog() => _telemetryLog.ToArray();

    public Task StartAsync()
    {
        if (_runTask is not null && !_runTask.IsCompleted)
            return _runTask;

        _runTask = Task.Run(() => ExecuteDownloadLifecycleAsync(_cts.Token));
        return _runTask;
    }

    public void Pause()
    {
        if (!_cts.IsCancellationRequested)
        {
            Log("درخواست توقف امن توسط کاربر ثبت شد؛ ذخیره وضعیت قطعات...");
            _cts.Cancel();
        }
    }

    private async Task ExecuteDownloadLifecycleAsync(CancellationToken ct)
    {
        try
        {
            _item.ErrorMessage = null;
            _item.Status = DownloadStatus.Probing;
            _item.LastActivityAt = DateTime.Now;
            NotifyProgress();

            string userAgent = string.IsNullOrWhiteSpace(_item.CustomUserAgent)
                ? _settings.DefaultUserAgent
                : _item.CustomUserAgent;

            // Fast Offline / Expired-Link Recovery:
            // If all segments are ALREADY 100% downloaded on disk (e.g., user freed disk space after a WaitingForDiskSpace pause),
            // jump straight to verification & assembly without requiring the remote download URL to still be alive!
            bool alreadyAllSegmentsOnDisk = false;
            bool hasExistingSegments;
            lock (_item.Segments)
            {
                hasExistingSegments = _item.Segments.Count > 0;
            }

            if (hasExistingSegments && _item.TotalBytes > 0)
            {
                FileIntegrityService.ReconcileSegmentsWithDisk(_item);
                alreadyAllSegmentsOnDisk = _segmentManager.AreAllSegmentsCompleted(_item);
            }

            if (!alreadyAllSegmentsOnDisk)
            {
                // 1. Probe URL metadata (Range support, size, ETag, Last-Modified, filename)
                var probeAdapter = _networkManager.SelectAdapterForSegment(
                    _item.NetworkMode, _item.SelectedNetworkIds, allowFailover: _settings.AutoFailoverOnNetworkDrop);
                var probeClient = _networkManager.GetHttpClientForAdapter(probeAdapter);

                Log("بررسی سرور برای پشتیبانی از HTTP Range، اندازه فایل و ETag...");
                var probe = await AdaptiveConnectionEngine.ProbeUrlAsync(
                    probeClient, _item.Url, userAgent, _item.CustomReferer, ct, _item.CustomCookieHeader).ConfigureAwait(false);

                if (!probe.Success)
                {
                    // Fallback to default system routing if pinned adapter failed during probe
                    if (probeAdapter is not null && _settings.AutoFailoverOnNetworkDrop)
                    {
                        _networkManager.ReportError(probeAdapter.Id);
                        Log($"پاسخ نگرفتن از {probeAdapter.Name}؛ تلاش مجدد با مسیر پیش‌فرض...");
                        probe = await AdaptiveConnectionEngine.ProbeUrlAsync(
                            _networkManager.ClientPool.GetDefaultClient(), _item.Url, userAgent, _item.CustomReferer, ct, _item.CustomCookieHeader)
                            .ConfigureAwait(false);
                    }

                    if (!probe.Success)
                    {
                        _item.Status = DownloadStatus.Failed;
                        _item.ErrorMessage = probe.ErrorMessage ?? "خطا در برقراری ارتباط با سرور";
                        await PersistSafeAsync().ConfigureAwait(false);
                        NotifyProgress();
                        return;
                    }
                }

                if (!string.IsNullOrWhiteSpace(probe.FinalUrl))
                    _item.Url = probe.FinalUrl;

                if (string.IsNullOrWhiteSpace(_item.FileName))
                    _item.FileName = probe.SuggestedFileName;

                // 2. Validate ETag / Last-Modified version consistency before resuming
                bool versionChanged = hasExistingSegments && _settings.StrictETagValidation &&
                    !FileIntegrityService.IsRemoteVersionConsistent(
                        _item.ETag, _item.LastModified, probe.ETag, probe.LastModified);

                bool sizeChanged = hasExistingSegments &&
                    _item.TotalBytes > 0 && probe.ContentLength > 0 &&
                    _item.TotalBytes != probe.ContentLength;

                if (versionChanged || sizeChanged || (hasExistingSegments && !probe.SupportsRange))
                {
                    if (versionChanged || sizeChanged)
                    {
                        _item.IntegrityStatus = IntegrityState.VersionChanged;
                        Log("هشدار سلامت: نسخه فایل روی سرور (ETag/Last-Modified یا حجم) تغییر کرده است! پاکسازی قطعات قدیمی و شروع مجدد ایمن...");
                    }
                    else
                    {
                        Log("سرور از Range پشتیبانی نمی‌کند؛ شروع مجدد ایمن از بایت صفر برای جلوگیری از خرابی فایل...");
                    }
                    _segmentManager.ResetTempWorkspace(_item);
                    hasExistingSegments = false;
                }

                _item.SupportsRange = probe.SupportsRange;
                _item.TotalBytes = probe.ContentLength;
                _item.ETag = probe.ETag ?? _item.ETag;
                _item.LastModified = probe.LastModified ?? _item.LastModified;
                _item.ContentType = probe.ContentType ?? _item.ContentType;
                _item.IntegrityStatus = IntegrityState.Pending;

                // Resolve active NIC count for initial connection calculation
                var activeNics = _networkManager.ResolveCandidateAdapters(
                    _item.NetworkMode, _item.SelectedNetworkIds, _settings.AutoFailoverOnNetworkDrop);
                UpdateActiveNetworksSummary(activeNics);

                _adaptiveEngine = new AdaptiveConnectionEngine(
                    _item.ConnectionMode,
                    _item.SupportsRange,
                    _item.TotalBytes,
                    Math.Max(1, activeNics.Count));

                _item.TargetConnections = _adaptiveEngine.CurrentTarget;
                _item.OptimalConnections = _adaptiveEngine.CurrentTarget;

                Log(_item.SupportsRange
                    ? $"سرور از Range پشتیبانی می‌کند | حجم: {FormatHelper.FormatBytes(_item.TotalBytes)} | شروع با {_item.TargetConnections} کانکشن | شبکه‌های فعال: {_item.ActiveNetworksSummary}"
                    : $"سرور از Range پشتیبانی نمی‌کند -> دانلود ایمن تک‌کانکشنه | حجم: {FormatHelper.FormatBytes(_item.TotalBytes)}");

                // 3. Initialize or reconcile segments with disk
                if (!hasExistingSegments)
                {
                    _segmentManager.InitializeSegments(_item, _item.TargetConnections);
                }
                else
                {
                    long reconciled = FileIntegrityService.ReconcileSegmentsWithDisk(_item);
                    Log($"ادامه دانلود از روی دیسک: {FormatHelper.FormatBytes(reconciled)} بازیابی و تطبیق داده شد.");
                }

                // 3.5 Pre-flight Disk Space Check BEFORE downloading remaining bytes!
                if (_item.TotalBytes > 0)
                {
                    long remainingToDownload = Math.Max(0, _item.TotalBytes - _item.DownloadedBytes);
                    var dlSpaceCheck = DiskSpaceGuard.CheckForDownload(_item.TempDirectory, remainingToDownload);
                    if (!dlSpaceCheck.HasEnoughSpace)
                    {
                        await HandleInsufficientDiskSpaceAsync(dlSpaceCheck.Message).ConfigureAwait(false);
                        return;
                    }
                }
            }
            else
            {
                Log("همه قطعات فایل ۱۰۰٪ روی دیسک موجود است؛ ادامه مستقیم به مرحله بررسی سلامت و سرهم‌بندی...");
            }

            // 4 & 5. Self-healing Download -> Spot-Check -> Assembly & Archive Verification Loop
            for (int healCycle = 0; healCycle <= MaxSelfHealCycles; healCycle++)
            {
                if (!_segmentManager.AreAllSegmentsCompleted(_item))
                {
                    _item.Status = DownloadStatus.Downloading;
                    await PersistSafeAsync().ConfigureAwait(false);
                    NotifyProgress();

                    await RunWorkersUntilDoneAsync(ct).ConfigureAwait(false);

                    if (_diskFullAborted)
                    {
                        await HandleInsufficientDiskSpaceAsync(_diskFullMessage ?? "فضای دیسک پر شده است! لطفاً فضا خالی کنید و «ادامه» را بزنید.").ConfigureAwait(false);
                        return;
                    }

                    if (_versionAborted)
                    {
                        _item.Status = DownloadStatus.IntegrityError;
                        _item.IntegrityStatus = IntegrityState.VersionChanged;
                        _item.SpeedBytesPerSec = 0;
                        _item.ActiveConnections = 0;
                        await PersistSafeAsync().ConfigureAwait(false);
                        NotifyProgress();
                        return;
                    }

                    if (ct.IsCancellationRequested)
                    {
                        MarkPausedCleanly();
                        await PersistSafeAsync().ConfigureAwait(false);
                        NotifyProgress();
                        return;
                    }

                    if (!_segmentManager.AreAllSegmentsCompleted(_item))
                    {
                        _item.Status = DownloadStatus.Failed;
                        _item.SpeedBytesPerSec = 0;
                        _item.ActiveConnections = 0;
                        if (string.IsNullOrWhiteSpace(_item.ErrorMessage))
                            _item.ErrorMessage = "برخی قطعات پس از تلاش‌های مجدد تکمیل نشدند. می‌توانید دوباره ادامه دهید.";
                        await PersistSafeAsync().ConfigureAwait(false);
                        NotifyProgress();
                        return;
                    }
                }

                // 4.5 Pre-Assembly Server Boundary Spot-Check on segments that had retries (catches silent flaky-network corruption BEFORE assembly!)
                if (healCycle < MaxSelfHealCycles && _item.SupportsRange && _item.TotalBytes > 0 && _settings.VerifyIntegrityAndSha256)
                {
                    var corruptedSegs = await SpotCheckSuspiciousSegmentsAgainstServerAsync(userAgent, ct).ConfigureAwait(false);
                    if (corruptedSegs.Count > 0)
                    {
                        string segList = string.Join(", ", corruptedSegs.Select(s => $"#{s.Index}"));
                        Log($"⚠️ تشخیص خرابی در قطعات {segList} پیش از سرهم‌بندی! دانلود مجدد خودکار فقط همین قطعات...");
                        _item.AdaptiveStatusNote = $"ترمیم خودکار قطعات آسیب‌دیده ({segList})...";
                        foreach (var bad in corruptedSegs)
                        {
                            _segmentManager.ResetSingleSegment(_item, bad);
                        }
                        await PersistSafeAsync().ConfigureAwait(false);
                        NotifyProgress();
                        continue; // Re-download ONLY the reset segments!
                    }
                }

                // 5. Disk Space Check + Assembly + SHA-256 + ZIP/RAR CRC Integrity Verification
                _item.Status = DownloadStatus.Assembling;
                _item.SpeedBytesPerSec = 0;
                _item.ActiveConnections = 0;
                _item.EstimatedRemaining = TimeSpan.Zero;
                Log("همه قطعات تکمیل شدند. بررسی فضای دیسک، سرهم‌بندی و تست سلامت آرشیو و SHA-256...");
                NotifyProgress();

                var assemblyResult = await _integrityService.VerifyAndAssembleAsync(
                    _item,
                    _settings,
                    (pct, msg) =>
                    {
                        _item.Status = pct >= 93 ? DownloadStatus.Verifying : DownloadStatus.Assembling;
                        _item.AdaptiveStatusNote = msg;
                        NotifyProgress();
                    },
                    ct).ConfigureAwait(false);

                if (assemblyResult.IsInsufficientDiskSpace)
                {
                    await HandleInsufficientDiskSpaceAsync(assemblyResult.Message).ConfigureAwait(false);
                    return;
                }

                if (!assemblyResult.Success)
                {
                    // Self-Healing: if archive CRC/header check pinpointed damaged segment(s) and server supports Range,
                    // automatically re-download ONLY those damaged segment(s) instead of failing the whole file!
                    if (healCycle < MaxSelfHealCycles &&
                        assemblyResult.State == IntegrityState.SegmentCorrupted &&
                        _item.SupportsRange &&
                        _item.TotalBytes > 0)
                    {
                        var resetIds = _segmentManager.ResetSegmentsForByteRange(
                            _item,
                            assemblyResult.CorruptedByteStart,
                            assemblyResult.CorruptedByteEnd);

                        if (resetIds.Count > 0)
                        {
                            string list = string.Join(", ", resetIds.Select(i => $"#{i}"));
                            string healMsg = $"⚠️ {assemblyResult.Message} — شروع ترمیم خودکار (دانلود مجدد فقط قطعات {list}، تلاش {healCycle + 1}/{MaxSelfHealCycles})...";
                            Log(healMsg);
                            _item.AdaptiveStatusNote = $"ترمیم خودکار قطعات خراب ({list})...";
                            await PersistSafeAsync().ConfigureAwait(false);
                            NotifyProgress();
                            continue;
                        }
                    }

                    _item.Status = DownloadStatus.IntegrityError;
                    _item.IntegrityStatus = assemblyResult.State;
                    _item.ComputedSha256 = assemblyResult.ComputedSha256;
                    _item.ErrorMessage = assemblyResult.Message;
                    Log($"خطای سلامت فایل: {assemblyResult.Message}");
                    await PersistSafeAsync().ConfigureAwait(false);
                    NotifyProgress();
                    UserAlertRaised?.Invoke(_item, "خطای سلامت فایل", $"{_item.FileName}\n\n{assemblyResult.Message}", true);
                    return;
                }

                _item.FinalFilePath = assemblyResult.FinalFilePath ?? Path.Combine(_item.SaveDirectory, _item.FileName);
                _item.ComputedSha256 = assemblyResult.ComputedSha256;
                _item.IntegrityStatus = assemblyResult.State;
                _item.DownloadedBytes = _item.TotalBytes > 0 ? _item.TotalBytes : _segmentManager.ComputeTotalDownloadedBytes(_item);
                if (_item.TotalBytes <= 0)
                    _item.TotalBytes = _item.DownloadedBytes;
                _item.Status = DownloadStatus.Completed;
                _item.CompletedAt = DateTime.Now;
                _item.LastActivityAt = DateTime.Now;
                _item.AdaptiveStatusNote = assemblyResult.Message;
                Log($"دانلود تکمیل شد! {assemblyResult.Message}");

                await PersistSafeAsync().ConfigureAwait(false);
                NotifyProgress();
                return;
            }
        }
        catch (OperationCanceledException)
        {
            MarkPausedCleanly();
            await PersistSafeAsync().ConfigureAwait(false);
            NotifyProgress();
        }
        catch (Exception ex) when (DiskSpaceGuard.IsDiskFullException(ex))
        {
            await HandleInsufficientDiskSpaceAsync("فضای دیسک پر شده است! قطعات دانلودشده کاملاً حفظ شده‌اند؛ لطفاً فضا خالی کنید و «ادامه» را بزنید.").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _item.Status = DownloadStatus.Failed;
            _item.SpeedBytesPerSec = 0;
            _item.ActiveConnections = 0;
            _item.ErrorMessage = ex.Message;
            Log($"خطای غیرمنتظره: {ex.Message}");
            await PersistSafeAsync().ConfigureAwait(false);
            NotifyProgress();
        }
    }

    private async Task RunWorkersUntilDoneAsync(CancellationToken ct)
    {
        _versionAborted = false;
        _diskFullAborted = false;
        _diskFullMessage = null;

        using var workersCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _workersAbortCts = workersCts;
        using var monitorCts = CancellationTokenSource.CreateLinkedTokenSource(workersCts.Token);
        var monitorTask = RunTelemetryAndAdaptiveLoopAsync(workersCts.Token, monitorCts.Token);

        Action<NetworkAdapterInfo> onNewAdapter = nic =>
        {
            if (!workersCts.IsCancellationRequested && _item.SupportsRange)
            {
                TryHotJoinIdleNetworks(workersCts.Token, $"شبکه جدید تست و وارد مدار شد: {nic.Name} ({nic.LocalIpAddress} | Ping {nic.LatencyMs}ms)");
            }
        };
        _networkManager.NewAdapterVerified += onNewAdapter;

        try
        {
            int targetConns = Math.Clamp(_item.TargetConnections > 0 ? _item.TargetConnections : 8, 1, 32);
            SpawnWorkersUpTo(targetConns, workersCts.Token);

            while (true)
            {
                Task[] snapshot;
                lock (_workersLock)
                {
                    snapshot = _workerTasks.Where(t => !t.IsCompleted).ToArray();
                }

                if (snapshot.Length == 0)
                    break;

                try
                {
                    await Task.WhenAll(snapshot).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_versionAborted || _diskFullAborted)
                {
                    break;
                }
            }
        }
        finally
        {
            _networkManager.NewAdapterVerified -= onNewAdapter;
            monitorCts.Cancel();
            try { await monitorTask.ConfigureAwait(false); } catch (OperationCanceledException) { }
            _workersAbortCts = null;
        }
    }

    private async Task HandleInsufficientDiskSpaceAsync(string message)
    {
        MarkPausedCleanly();
        _item.Status = DownloadStatus.WaitingForDiskSpace;
        _item.ErrorMessage = message;
        _item.AdaptiveStatusNote = "در انتظار خالی شدن فضای دیسک (قطعات حفظ شده‌اند)";
        Log($"⚠️ کمبود فضای دیسک: {message}");
        await PersistSafeAsync().ConfigureAwait(false);
        NotifyProgress();
        UserAlertRaised?.Invoke(_item, "کمبود فضای دیسک — AR_DL", $"{_item.FileName}\n\n{message}", true);
    }

    /// <summary>
    /// Before assembling, verifies boundary bytes (first 256B & last 256B) of any segment that experienced
    /// network retries/drops (plus first & last archive segments) against the server.
    /// Gracefully skips if the server is temporarily unreachable or the link expired.
    /// </summary>
    private async Task<List<DownloadSegment>> SpotCheckSuspiciousSegmentsAgainstServerAsync(string userAgent, CancellationToken ct)
    {
        List<DownloadSegment> toCheck;
        lock (_item.Segments)
        {
            var ordered = _item.Segments.OrderBy(s => s.StartByte).ToList();
            if (ordered.Count == 0) return [];

            var set = new HashSet<DownloadSegment>();
            // Always check first and last segment (archive headers / ZIP central directory) + any segment that had retries!
            set.Add(ordered[0]);
            set.Add(ordered[^1]);
            foreach (var s in ordered)
            {
                if (s.RetryCount > 0)
                    set.Add(s);
            }
            toCheck = set.Where(s => s.ExpectedLength >= 512 && File.Exists(s.TempFilePath)).ToList();
        }

        if (toCheck.Count == 0) return [];

        _item.Status = DownloadStatus.Verifying;
        _item.AdaptiveStatusNote = $"راستی‌آزمایی قطعات با سرور ({toCheck.Count} قطعه)...";
        NotifyProgress();

        var corrupted = new List<DownloadSegment>();
        var client = _networkManager.ClientPool.GetDefaultClient();

        foreach (var seg in toCheck)
        {
            if (ct.IsCancellationRequested) break;

            bool headOk = await VerifySliceAgainstServerAsync(client, seg, 0, 256, userAgent, ct).ConfigureAwait(false);
            if (!headOk)
            {
                corrupted.Add(seg);
                continue;
            }

            long tailLocalOffset = seg.ExpectedLength - 256;
            bool tailOk = await VerifySliceAgainstServerAsync(client, seg, tailLocalOffset, 256, userAgent, ct).ConfigureAwait(false);
            if (!tailOk)
            {
                corrupted.Add(seg);
            }
        }

        return corrupted;
    }

    private async Task<bool> VerifySliceAgainstServerAsync(
        HttpClient client,
        DownloadSegment seg,
        long localOffset,
        int length,
        string userAgent,
        CancellationToken ct)
    {
        long remoteStart = seg.StartByte + localOffset;
        long remoteEnd = remoteStart + length - 1;

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, _item.Url);
            req.Headers.TryAddWithoutValidation("Accept", "*/*");
            req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
            if (!string.IsNullOrWhiteSpace(userAgent))
                req.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            if (!string.IsNullOrWhiteSpace(_item.CustomReferer))
                req.Headers.TryAddWithoutValidation("Referer", _item.CustomReferer);
            if (!string.IsNullOrWhiteSpace(_item.CustomCookieHeader))
                req.Headers.TryAddWithoutValidation("Cookie", _item.CustomCookieHeader);
            req.Headers.Range = new RangeHeaderValue(remoteStart, remoteEnd);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(6));

            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                .ConfigureAwait(false);

            // If link expired or server throttled spot-check, don't falsely mark segment corrupt
            if (resp.StatusCode != HttpStatusCode.PartialContent)
                return true;

            if (resp.Content.Headers.ContentRange?.From != remoteStart)
                return true;

            byte[] remoteBytes = await resp.Content.ReadAsByteArrayAsync(timeoutCts.Token).ConfigureAwait(false);
            if (remoteBytes.Length != length)
                return true;

            byte[] localBytes = new byte[length];
            await using var fs = new FileStream(seg.TempFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (localOffset + length > fs.Length)
                return false;
            fs.Seek(localOffset, SeekOrigin.Begin);
            await fs.ReadExactlyAsync(localBytes, ct).ConfigureAwait(false);

            return localBytes.AsSpan().SequenceEqual(remoteBytes);
        }
        catch
        {
            // Network/timeout during optional spot-check -> do not falsely fail; local archive verifier still runs!
            return true;
        }
    }

    private void SpawnWorkersUpTo(int targetCount, CancellationToken ct)
    {
        lock (_workersLock)
        {
            _workerTasks.RemoveAll(t => t.IsCompleted);
            int toAdd = Math.Max(0, targetCount - _workerTasks.Count);
            for (int i = 0; i < toAdd; i++)
            {
                int staggerMs = i * 25;
                _workerTasks.Add(Task.Run(async () =>
                {
                    if (staggerMs > 0)
                    {
                        try { await Task.Delay(staggerMs, ct).ConfigureAwait(false); }
                        catch (OperationCanceledException) { return; }
                    }
                    await WorkerLoopAsync(ct).ConfigureAwait(false);
                }, ct));
            }
        }
    }

    private async Task WorkerLoopAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref _activeWorkerCount);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // Respect adaptive scale-down: if current workers exceed target, exit gracefully after segment finishes
                if (_adaptiveEngine is not null && Volatile.Read(ref _activeWorkerCount) > _adaptiveEngine.CurrentTarget)
                {
                    // Only exit if at least one worker remains alive
                    if (Volatile.Read(ref _activeWorkerCount) > 1)
                        break;
                }

                var segment = _segmentManager.TryClaimPendingSegment(_item)
                              ?? _segmentManager.TrySplitLargestSegment(_item);

                if (segment is null)
                    break;

                await DownloadSegmentWithRetriesAsync(segment, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            Interlocked.Decrement(ref _activeWorkerCount);
        }
    }

    private async Task DownloadSegmentWithRetriesAsync(DownloadSegment segment, CancellationToken ct)
    {
        int maxRetries = Math.Max(1, _settings.MaxRetryAttempts);
        string? failedAdapterId = null;
        string userAgent = string.IsNullOrWhiteSpace(_item.CustomUserAgent)
            ? _settings.DefaultUserAgent
            : _item.CustomUserAgent;

        int bufferSize = Math.Clamp(_settings.BufferSizeKB, 32, 512) * 1024;
        var buffer = ArrayPool<byte>.Shared.Rent(bufferSize);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                long requestStart;
                long requestEnd;
                long resumeOffset;

                // Zero-Hole Reconciliation: clamp DownloadedBytes to actual flushed disk file size BEFORE requesting!
                long diskLength = File.Exists(segment.TempFilePath) ? new FileInfo(segment.TempFilePath).Length : 0;

                lock (segment.SyncRoot)
                {
                    if (segment.DownloadedBytes > diskLength)
                        segment.DownloadedBytes = diskLength;

                    if (segment.ExpectedLength > 0 && segment.DownloadedBytes >= segment.ExpectedLength)
                    {
                        segment.Status = SegmentStatus.Completed;
                        segment.CurrentSpeedBytesPerSec = 0;
                        return;
                    }

                    resumeOffset = segment.DownloadedBytes;
                    requestStart = segment.StartByte + resumeOffset;
                    requestEnd = segment.EndByte;
                    segment.Status = SegmentStatus.Connecting;
                }

                // 4 KB Rolling Seam Overlap Verification on every Range retry/resume!
                // If a flaky network/CDN/proxy shifted or corrupted tail bytes on disconnect, we catch it IMMEDIATELY per segment.
                int overlapLen = 0;
                byte[]? expectedTailOverlap = null;
                if (_item.SupportsRange && resumeOffset >= SeamOverlapBytes && File.Exists(segment.TempFilePath))
                {
                    try
                    {
                        expectedTailOverlap = new byte[SeamOverlapBytes];
                        await using var verifyFs = new FileStream(segment.TempFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                        if (verifyFs.Length >= resumeOffset)
                        {
                            verifyFs.Seek(resumeOffset - SeamOverlapBytes, SeekOrigin.Begin);
                            await verifyFs.ReadExactlyAsync(expectedTailOverlap, ct).ConfigureAwait(false);
                            overlapLen = SeamOverlapBytes;
                        }
                        else
                        {
                            expectedTailOverlap = null;
                        }
                    }
                    catch
                    {
                        expectedTailOverlap = null;
                        overlapLen = 0;
                    }
                }

                long wireRangeStart = requestStart - overlapLen;

                // Atomically acquire best network adapter (increments ActiveSegmentCount under lock
                // so parallel workers split evenly across Ethernet + Wi-Fi / USB Mobile from millisecond 1!)
                var (adapter, isMultiNic) = _networkManager.AcquireAdapterForSegment(
                    _item.NetworkMode,
                    _item.SelectedNetworkIds,
                    excludeAdapterId: failedAdapterId,
                    allowFailover: _settings.AutoFailoverOnNetworkDrop);

                string? adapterId = adapter?.Id;
                lock (segment.SyncRoot)
                {
                    segment.AssignedNetworkId = adapterId;
                    segment.AssignedNetworkName = adapter is not null
                        ? $"{adapter.Name} ({adapter.LocalIpAddress})"
                        : "پیش‌فرض سیستم";
                    segment.AssignedLocalIp = adapter?.LocalIpAddress;
                }

                try
                {
                    var client = _networkManager.GetHttpClientForAdapter(adapter, strictMultiNicPinning: isMultiNic);
                    using var req = new HttpRequestMessage(HttpMethod.Get, _item.Url);
                    req.Headers.TryAddWithoutValidation("Accept", "*/*");
                    req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
                    if (!string.IsNullOrWhiteSpace(userAgent))
                        req.Headers.TryAddWithoutValidation("User-Agent", userAgent);
                    if (!string.IsNullOrWhiteSpace(_item.CustomReferer))
                        req.Headers.TryAddWithoutValidation("Referer", _item.CustomReferer);
                    if (!string.IsNullOrWhiteSpace(_item.CustomCookieHeader))
                        req.Headers.TryAddWithoutValidation("Cookie", _item.CustomCookieHeader);

                    if (_item.SupportsRange && requestEnd >= wireRangeStart)
                    {
                        req.Headers.Range = new RangeHeaderValue(wireRangeStart, requestEnd);
                        // Send If-Range for server-side version integrity guarantee
                        if (!string.IsNullOrWhiteSpace(_item.ETag))
                        {
                            req.Headers.TryAddWithoutValidation("If-Range", _item.ETag);
                        }
                        else if (!string.IsNullOrWhiteSpace(_item.LastModified))
                        {
                            req.Headers.TryAddWithoutValidation("If-Range", _item.LastModified);
                        }
                    }

                    using var headerTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    headerTimeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_settings.ConnectionTimeoutSeconds, 10, 90)));

                    using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, headerTimeoutCts.Token)
                        .ConfigureAwait(false);

                    // Detect server rate-limiting / congestion
                    if (resp.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                    {
                        Interlocked.Increment(ref _recentThrottleErrors);
                        throw new HttpRequestException($"محدودیت سرور: HTTP {(int)resp.StatusCode}", null, resp.StatusCode);
                    }

                    // Anti-Captive-Portal / Anti-HTML-Error-Page Guard:
                    // Never silently write an ISP/WAF/CDN HTML error page into a binary ZIP/RAR/EXE segment!
                    string? respMediaType = resp.Content.Headers.ContentType?.MediaType;
                    bool expectedHtml = !string.IsNullOrWhiteSpace(_item.ContentType) &&
                                        _item.ContentType.Contains("html", StringComparison.OrdinalIgnoreCase);
                    if (!expectedHtml &&
                        !string.IsNullOrWhiteSpace(respMediaType) &&
                        respMediaType.Contains("text/html", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new IOException("پاسخ نامعتبر HTML از سرور/شبکه به‌جای بایت‌های فایل دریافت شد؛ تلاش مجدد...");
                    }

                    // Guard against unexpected transparent Content-Encoding shifting byte offsets
                    if (_item.SupportsRange &&
                        resp.Content.Headers.ContentEncoding.Any(enc => !enc.Equals("identity", StringComparison.OrdinalIgnoreCase)))
                    {
                        throw new IOException("پاسخ فشرده‌شده نامعتبر برای درخواست Range دریافت شد؛ تلاش مجدد...");
                    }

                    // Strict Range / 206 Partial Content & Content-Range Validation!
                    if (_item.SupportsRange && requestEnd >= wireRangeStart)
                    {
                        if (resp.StatusCode == HttpStatusCode.OK)
                        {
                            // A 200 OK on a Range request means either:
                            // (a) Captive portal / error page on byte 0, OR
                            // (b) Remote file changed (If-Range mismatch)
                            long? respLen = resp.Content.Headers.ContentLength;
                            bool exactFullFileFromZero = wireRangeStart == 0 &&
                                                         _item.TotalBytes > 0 &&
                                                         requestEnd == _item.TotalBytes - 1 &&
                                                         respLen == _item.TotalBytes;

                            if (!exactFullFileFromZero)
                            {
                                if (wireRangeStart > 0 && respLen == _item.TotalBytes)
                                {
                                    _item.IntegrityStatus = IntegrityState.VersionChanged;
                                    _item.ErrorMessage = "فایل روی سرور حین دانلود تغییر کرده است (پاسخ 200 به‌جای 206). برای جلوگیری از خرابی، دانلود متوقف شد.";
                                    Log(_item.ErrorMessage);
                                    lock (segment.SyncRoot) { segment.Status = SegmentStatus.Failed; }
                                    _versionAborted = true;
                                    _workersAbortCts?.Cancel();
                                    return;
                                }

                                throw new IOException($"پاسخ غیرمنتظره HTTP 200 به‌جای 206 (Range {wireRangeStart}-{requestEnd})؛ رد شد برای جلوگیری از خرابی فایل.");
                            }
                        }
                        else if (resp.StatusCode == HttpStatusCode.PartialContent)
                        {
                            var contentRange = resp.Content.Headers.ContentRange;
                            if (contentRange is null || !contentRange.HasRange || contentRange.From != wireRangeStart)
                            {
                                throw new IOException(
                                    $"عدم تطابق هدر Content-Range سرور (انتظار شروع {wireRangeStart}، دریافتی {contentRange?.From})؛ رد شد برای جلوگیری از خرابی.");
                            }

                            if (_item.TotalBytes > 0 && contentRange.HasLength && contentRange.Length != _item.TotalBytes)
                            {
                                _item.IntegrityStatus = IntegrityState.VersionChanged;
                                _item.ErrorMessage = $"حجم فایل روی سرور تغییر کرده است ({contentRange.Length} به‌جای {_item.TotalBytes}).";
                                Log(_item.ErrorMessage);
                                lock (segment.SyncRoot) { segment.Status = SegmentStatus.Failed; }
                                _versionAborted = true;
                                _workersAbortCts?.Cancel();
                                return;
                            }
                        }
                    }

                    resp.EnsureSuccessStatusCode();

                    // Check ETag consistency on response
                    if (_settings.StrictETagValidation &&
                        !string.IsNullOrWhiteSpace(_item.ETag) &&
                        resp.Headers.ETag is not null &&
                        !string.Equals(_item.ETag.Trim(), resp.Headers.ETag.ToString().Trim(), StringComparison.Ordinal))
                    {
                        _item.IntegrityStatus = IntegrityState.VersionChanged;
                        _item.ErrorMessage = "تغییر ETag سرور حین دانلود شناسایی شد! برای جلوگیری از ترکیب دو نسخه متفاوت فایل، عملیات متوقف شد.";
                        Log(_item.ErrorMessage);
                        lock (segment.SyncRoot) { segment.Status = SegmentStatus.Failed; }
                        _versionAborted = true;
                        _workersAbortCts?.Cancel();
                        return;
                    }

                    _networkManager.ReportSuccess(adapterId);
                    failedAdapterId = null;

                    // CRITICAL INTEGRITY FIX: For non-Range downloads (or fresh 200 OK from byte 0),
                    // always truncate temp file and write from offset 0 so retries never append duplicate bytes!
                    bool restartFromZero = !_item.SupportsRange || (wireRangeStart == 0 && resp.StatusCode == HttpStatusCode.OK);

                    await using var netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);

                    // Verify 4 KB overlap seam BEFORE writing any new bytes to disk!
                    if (overlapLen > 0 && expectedTailOverlap is not null && !restartFromZero)
                    {
                        byte[] receivedOverlap = new byte[overlapLen];
                        int overlapRead = 0;
                        while (overlapRead < overlapLen)
                        {
                            using var overlapTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            overlapTimeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_settings.ConnectionTimeoutSeconds, 10, 90)));

                            int n = await netStream.ReadAsync(
                                receivedOverlap.AsMemory(overlapRead, overlapLen - overlapRead),
                                overlapTimeoutCts.Token).ConfigureAwait(false);
                            if (n == 0)
                                throw new IOException("اتصال حین بررسی 4KB تطابق قطعه قطع شد؛ تلاش مجدد...");
                            overlapRead += n;
                        }

                        if (!receivedOverlap.AsSpan().SequenceEqual(expectedTailOverlap))
                        {
                            Log($"⚠️ عدم تطابق بایت (4KB Seam Mismatch) در قطعه #{segment.Index}! پاکسازی و دانلود مجدد خودکار همین قطعه از ابتدا...");
                            _segmentManager.ResetSingleSegment(_item, segment);
                            continue;
                        }
                    }

                    lock (segment.SyncRoot)
                    {
                        if (restartFromZero)
                            segment.DownloadedBytes = 0;
                        segment.Status = SegmentStatus.Downloading;
                        segment.LastError = null;
                    }

                    var segDir = Path.GetDirectoryName(segment.TempFilePath);
                    if (!string.IsNullOrWhiteSpace(segDir))
                        Directory.CreateDirectory(segDir);

                    await using var fileStream = new FileStream(
                        segment.TempFilePath,
                        restartFromZero ? FileMode.Create : FileMode.OpenOrCreate,
                        FileAccess.Write,
                        FileShare.Read,
                        bufferSize,
                        FileOptions.Asynchronous);

                    long currentOffset;
                    lock (segment.SyncRoot)
                    {
                        // Never seek past EOF (prevents silent NTFS zero-filled sparse holes!)
                        if (segment.DownloadedBytes > fileStream.Length)
                            segment.DownloadedBytes = fileStream.Length;
                        currentOffset = segment.DownloadedBytes;
                    }

                    // Truncate any stale unconfirmed tail bytes beyond currentOffset
                    if (fileStream.Length != currentOffset)
                        fileStream.SetLength(currentOffset);
                    fileStream.Seek(currentOffset, SeekOrigin.Begin);

                    var segSpeedSw = Stopwatch.StartNew();
                    long segBytesSinceTick = 0;

                    while (!ct.IsCancellationRequested)
                    {
                        // Check dynamic work-stealing boundary before reading more
                        long remainingAllowed;
                        lock (segment.SyncRoot)
                        {
                            remainingAllowed = segment.EndByte >= segment.StartByte
                                ? segment.ExpectedLength - segment.DownloadedBytes
                                : long.MaxValue;
                        }

                        if (remainingAllowed <= 0)
                        {
                            break;
                        }

                        int toRead = (int)Math.Min(bufferSize, remainingAllowed);

                        using var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        readTimeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_settings.ConnectionTimeoutSeconds, 10, 90)));

                        int read = await netStream.ReadAsync(buffer.AsMemory(0, toRead), readTimeoutCts.Token)
                            .ConfigureAwait(false);

                        if (read == 0)
                            break;

                        // Re-check dynamic work-stealing bound atomically right before writing
                        int bytesToWrite;
                        bool completedNow = false;
                        lock (segment.SyncRoot)
                        {
                            long maxWrite = segment.EndByte >= segment.StartByte
                                ? segment.ExpectedLength - segment.DownloadedBytes
                                : read;

                            bytesToWrite = (int)Math.Min(read, Math.Max(0, maxWrite));
                        }

                        if (bytesToWrite <= 0)
                            break;

                        await fileStream.WriteAsync(buffer.AsMemory(0, bytesToWrite), ct).ConfigureAwait(false);

                        lock (segment.SyncRoot)
                        {
                            segment.DownloadedBytes += bytesToWrite;
                            if (segment.ExpectedLength > 0 && segment.DownloadedBytes >= segment.ExpectedLength)
                            {
                                completedNow = true;
                            }
                        }

                        Interlocked.Add(ref _totalWindowBytes, bytesToWrite);
                        _networkManager.ReportBytesTransferred(adapterId, bytesToWrite);

                        segBytesSinceTick += bytesToWrite;
                        if (segSpeedSw.ElapsedMilliseconds >= 400)
                        {
                            double speed = segBytesSinceTick / segSpeedSw.Elapsed.TotalSeconds;
                            lock (segment.SyncRoot)
                            {
                                segment.CurrentSpeedBytesPerSec = speed;
                            }
                            segBytesSinceTick = 0;
                            segSpeedSw.Restart();
                        }

                        // Apply speed limit if configured
                        await ApplySpeedLimitAsync(bytesToWrite, ct).ConfigureAwait(false);

                        if (completedNow)
                            break;
                    }

                    await fileStream.FlushAsync(ct).ConfigureAwait(false);

                    // Enforce exact physical file length matching DownloadedBytes / ExpectedLength
                    bool isDone;
                    lock (segment.SyncRoot)
                    {
                        if (!_item.SupportsRange || segment.EndByte < 0)
                        {
                            // Single unknown-size stream finished cleanly at EOF
                            segment.DownloadedBytes = fileStream.Length;
                            segment.EndByte = segment.StartByte + segment.DownloadedBytes - 1;
                            segment.Status = SegmentStatus.Completed;
                            segment.CurrentSpeedBytesPerSec = 0;
                            isDone = true;
                        }
                        else if (segment.DownloadedBytes >= segment.ExpectedLength)
                        {
                            if (fileStream.Length != segment.ExpectedLength)
                                fileStream.SetLength(segment.ExpectedLength);
                            segment.DownloadedBytes = segment.ExpectedLength;
                            segment.Status = SegmentStatus.Completed;
                            segment.CurrentSpeedBytesPerSec = 0;
                            isDone = true;
                        }
                        else
                        {
                            segment.DownloadedBytes = Math.Min(segment.DownloadedBytes, fileStream.Length);
                            isDone = false;
                        }
                    }

                    if (isDone)
                        return;

                    // Stream ended prematurely before ExpectedLength -> retry from exact DownloadedBytes
                    throw new IOException("اتصال قطعه پیش از اتمام بایت‌ها بسته شد؛ ادامه خودکار...");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    lock (segment.SyncRoot)
                    {
                        segment.Status = SegmentStatus.Paused;
                        segment.CurrentSpeedBytesPerSec = 0;
                    }
                    return;
                }
                catch (Exception ex) when (DiskSpaceGuard.IsDiskFullException(ex))
                {
                    var check = DiskSpaceGuard.CheckForDownload(_item.TempDirectory, Math.Max(0, _item.TotalBytes - _item.DownloadedBytes));
                    _diskFullMessage = !string.IsNullOrWhiteSpace(check.Message)
                        ? check.Message
                        : "فضای دیسک حین دانلود پر شد! قطعات دانلودشده حفظ شده‌اند؛ لطفاً فضا خالی کنید و «ادامه» را بزنید.";
                    _diskFullAborted = true;
                    lock (segment.SyncRoot)
                    {
                        segment.Status = SegmentStatus.Paused;
                        segment.CurrentSpeedBytesPerSec = 0;
                    }
                    _workersAbortCts?.Cancel();
                    return;
                }
                catch (Exception ex)
                {
                    _networkManager.ReportError(adapterId);
                    failedAdapterId = adapterId;

                    int attempt;
                    lock (segment.SyncRoot)
                    {
                        segment.RetryCount++;
                        attempt = segment.RetryCount;
                        segment.LastError = ex.Message;
                        segment.CurrentSpeedBytesPerSec = 0;
                    }

                    if (attempt > maxRetries)
                    {
                        lock (segment.SyncRoot)
                        {
                            segment.Status = SegmentStatus.Failed;
                        }
                        _item.ErrorMessage = $"قطعه {segment.Index}: {ex.Message}";
                        Log($"توقف قطعه #{segment.Index} پس از {maxRetries} بار تلاش: {ex.Message}");
                        return;
                    }

                    int backoffMs = Math.Min(8000, 400 * (1 << Math.Min(attempt, 4)));
                    Log($"تلاش مجدد قطعه #{segment.Index} ({attempt}/{maxRetries}) روی شبکه سالم دیگر: {ex.Message}");
                    await Task.Delay(backoffMs, ct).ConfigureAwait(false);
                }
                finally
                {
                    _networkManager.RegisterSegmentReleased(adapterId);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async Task ApplySpeedLimitAsync(int bytesJustRead, CancellationToken ct)
    {
        int limitKBps = _item.SpeedLimitKBps > 0 ? _item.SpeedLimitKBps : _settings.GlobalSpeedLimitKBps;
        if (limitKBps <= 0) return;

        long maxBytesPerSec = limitKBps * 1024L;
        long accumulated = Interlocked.Add(ref _speedBucketBytes, bytesJustRead);
        long now = Stopwatch.GetTimestamp();
        double elapsedSec = (double)(now - Interlocked.Read(ref _speedBucketTimestamp)) / Stopwatch.Frequency;

        if (elapsedSec >= 1.0)
        {
            Interlocked.Exchange(ref _speedBucketBytes, 0);
            Interlocked.Exchange(ref _speedBucketTimestamp, now);
            return;
        }

        double expectedSec = (double)accumulated / maxBytesPerSec;
        if (expectedSec > elapsedSec)
        {
            int delayMs = (int)Math.Clamp((expectedSec - elapsedSec) * 1000.0, 10, 500);
            await Task.Delay(delayMs, ct).ConfigureAwait(false);
        }
    }

    private long _lastHotJoinUtcTicks;

    private void TryHotJoinIdleNetworks(CancellationToken workersToken, string? triggerReason = null)
    {
        if (!_item.SupportsRange || _item.Status != DownloadStatus.Downloading || workersToken.IsCancellationRequested)
            return;

        // Throttle hot-join attempts to once every 2.5 seconds
        long nowTicks = DateTime.UtcNow.Ticks;
        long prevTicks = Interlocked.Read(ref _lastHotJoinUtcTicks);
        if ((nowTicks - prevTicks) < TimeSpan.FromSeconds(2.5).Ticks)
            return;

        var activeNics = _networkManager.ResolveCandidateAdapters(
            _item.NetworkMode, _item.SelectedNetworkIds, _settings.AutoFailoverOnNetworkDrop);

        if (activeNics.Count < 2)
            return;

        // Look for any verified/healthy NIC sitting completely idle (ActiveSegmentCount == 0)
        var idleNics = activeNics.Where(n => !n.IsDegraded && !n.IsProbingInternet && n.ActiveSegmentCount == 0).ToList();
        if (idleNics.Count == 0)
            return;

        long remaining = _item.TotalBytes > 0 ? Math.Max(0, _item.TotalBytes - _item.DownloadedBytes) : 0;
        if (remaining < SegmentManager.MinSplitRemainingBytes)
            return;

        if (Interlocked.CompareExchange(ref _lastHotJoinUtcTicks, nowTicks, prevTicks) != prevTicks)
            return;

        UpdateActiveNetworksSummary(activeNics);

        int newTarget = _adaptiveEngine is not null
            ? _adaptiveEngine.NotifyNewNetworkJoined(activeNics.Count)
            : Math.Min(32, _item.ActiveConnections + (idleNics.Count * 2));

        // Ensure we spawn at least 2 workers per newly idle NIC (up to 32) so it immediately steals segments!
        int desiredWorkers = Math.Clamp(Math.Max(newTarget, _item.ActiveConnections + (idleNics.Count * 2)), 1, 32);
        _item.TargetConnections = desiredWorkers;

        string names = string.Join(" + ", idleNics.Select(n => $"{n.Name} ({n.LocalIpAddress})"));
        string note = triggerReason ?? $"ورود خودکار شبکه جدید به مدار تجمیع: {names}";
        _item.AdaptiveStatusNote = note;
        Log(note);

        SpawnWorkersUpTo(desiredWorkers, workersToken);
    }

    private async Task RunTelemetryAndAdaptiveLoopAsync(CancellationToken workersToken, CancellationToken monitorToken)
    {
        var sw = Stopwatch.StartNew();
        int persistCounter = 0;
        double smoothedSpeed = 0;

        while (!monitorToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(1000, monitorToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            double elapsedSec = Math.Max(0.25, sw.Elapsed.TotalSeconds);
            sw.Restart();

            long deltaBytes = Interlocked.Exchange(ref _totalWindowBytes, 0);
            double instantSpeed = deltaBytes / elapsedSec;
            smoothedSpeed = smoothedSpeed <= 1 ? instantSpeed : (smoothedSpeed * 0.55) + (instantSpeed * 0.45);

            long downloaded = _segmentManager.ComputeTotalDownloadedBytes(_item);
            _item.DownloadedBytes = downloaded;
            _item.SpeedBytesPerSec = smoothedSpeed;
            if (smoothedSpeed > _item.PeakSpeedBytesPerSec)
                _item.PeakSpeedBytesPerSec = smoothedSpeed;

            _item.ActiveConnections = Volatile.Read(ref _activeWorkerCount);
            _item.LastActivityAt = DateTime.Now;

            if (_item.TotalBytes > 0 && smoothedSpeed > 100)
            {
                long remaining = Math.Max(0, _item.TotalBytes - downloaded);
                _item.EstimatedRemaining = TimeSpan.FromSeconds(remaining / smoothedSpeed);
            }
            else
            {
                _item.EstimatedRemaining = null;
            }

            // Refresh active network summary & auto-join any newly connected/enabled idle NIC live!
            var activeNics = _networkManager.ResolveCandidateAdapters(
                _item.NetworkMode, _item.SelectedNetworkIds, _settings.AutoFailoverOnNetworkDrop);
            UpdateActiveNetworksSummary(activeNics);
            TryHotJoinIdleNetworks(workersToken);

            // Evaluate Adaptive Connection Engine
            if (_adaptiveEngine is not null)
            {
                int throttleCount = Interlocked.Exchange(ref _recentThrottleErrors, 0);
                long remainingBytes = _item.TotalBytes > 0 ? Math.Max(0, _item.TotalBytes - downloaded) : 0;

                var decision = _adaptiveEngine.EvaluateWindow(
                    smoothedSpeed,
                    _item.ActiveConnections,
                    remainingBytes,
                    throttleCount);

                _item.TargetConnections = decision.RecommendedConnections;
                _item.OptimalConnections = _adaptiveEngine.BestObservedConnections;
                _item.AdaptiveStatusNote = decision.Reason;

                if (decision.ShouldScaleUp)
                {
                    Log($"موتور هوشمند: {decision.Reason}");
                    SpawnWorkersUpTo(decision.RecommendedConnections, workersToken);
                }
                else if (decision.ShouldScaleDown)
                {
                    Log($"موتور هوشمند: {decision.Reason}");
                }
            }

            NotifyProgress();

            // Persist segment offsets & manifest every 2 seconds for crash resilience
            persistCounter++;
            if (persistCounter >= 2)
            {
                persistCounter = 0;
                _segmentManager.SaveManifestSafe(_item);
                await PersistSafeAsync().ConfigureAwait(false);
            }
        }
    }

    private void UpdateActiveNetworksSummary(List<NetworkAdapterInfo> activeNics)
    {
        if (_item.NetworkMode == NetworkDispatchMode.SystemDefault || activeNics.Count == 0)
        {
            _item.ActiveNetworksSummary = "پیش‌فرض ویندوز";
            return;
        }

        _item.ActiveNetworksSummary = activeNics.Count == 1
            ? activeNics[0].Name
            : $"{activeNics.Count} شبکه ({string.Join(" + ", activeNics.Select(n => n.Name))})";
    }

    private void MarkPausedCleanly()
    {
        _item.Status = DownloadStatus.Paused;
        _item.SpeedBytesPerSec = 0;
        _item.ActiveConnections = 0;
        _item.EstimatedRemaining = null;
        _item.DownloadedBytes = _segmentManager.ComputeTotalDownloadedBytes(_item);
        lock (_item.Segments)
        {
            foreach (var seg in _item.Segments)
            {
                lock (seg.SyncRoot)
                {
                    if (seg.Status is SegmentStatus.Downloading or SegmentStatus.Connecting)
                        seg.Status = SegmentStatus.Paused;
                    seg.CurrentSpeedBytesPerSec = 0;
                }
            }
        }
        _segmentManager.SaveManifestSafe(_item);
    }

    private async Task PersistSafeAsync()
    {
        try
        {
            await _database.UpsertDownloadWithSegmentsAsync(_item).ConfigureAwait(false);
        }
        catch
        {
            // Never crash download loop due to transient DB busy
        }
    }

    private void Log(string message)
    {
        string entry = $"[{DateTime.Now:HH:mm:ss}] {message}";
        _telemetryLog.Enqueue(entry);
        while (_telemetryLog.Count > 120)
            _telemetryLog.TryDequeue(out _);

        TelemetryLogged?.Invoke(_item, entry);
    }

    private void NotifyProgress() => ProgressUpdated?.Invoke(_item);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _cts.Dispose();
    }
}
