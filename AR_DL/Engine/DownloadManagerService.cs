using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using AR_DL.Data;
using AR_DL.Engine.Adaptive;
using AR_DL.Engine.Integrity;
using AR_DL.Engine.Network;
using AR_DL.Localization;
using AR_DL.Models;

namespace AR_DL.Engine;

public sealed partial class DownloadManagerService : IAsyncDisposable
{
    private readonly DownloadDatabase _database;
    private readonly NetworkManager _networkManager;
    private readonly SegmentManager _segmentManager = new();
    private readonly FileIntegrityService _integrityService = new();
    private readonly ConcurrentDictionary<string, DownloadItem> _items = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DownloadTaskController> _activeControllers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DownloadQueue> _queues = new(StringComparer.Ordinal);
    private readonly Timer _schedulerTimer;
    private bool _isInitialized;

    public AppSettings Settings { get; private set; } = new();
    public NetworkManager NetworkManager => _networkManager;
    public DownloadDatabase Database => _database;

    public event Action<DownloadItem>? DownloadAdded;
    public event Action<DownloadItem>? DownloadUpdated;
    public event Action<string>? DownloadRemoved;
    public event Action<DownloadItem, string>? TelemetryLogged;
    public event Action<DownloadItem, string, string, bool>? UserAlertRaised;
    public event Action? QueuesChanged;

    public DownloadManagerService(string? customDbPath = null)
    {
        _database = new DownloadDatabase(customDbPath);
        _networkManager = new NetworkManager();
        _schedulerTimer = new Timer(_ => _ = TickQueuesAndSchedulesAsync(), null, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(4));
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_isInitialized) return;
        await _database.InitializeAsync(ct).ConfigureAwait(false);
        Settings = await _database.LoadSettingsAsync(ct).ConfigureAwait(false);
        _networkManager.ApplyPreferredSelection(Settings.PreferredNetworkIds);

        var loadedQueues = await _database.LoadQueuesAsync(ct).ConfigureAwait(false);
        _queues.Clear();
        foreach (var q in loadedQueues)
            _queues[q.Name] = q;

        var loadedItems = await _database.LoadAllDownloadsAsync(ct).ConfigureAwait(false);
        _items.Clear();
        foreach (var item in loadedItems)
            _items[item.Id] = item;

        _isInitialized = true;
    }

    public IReadOnlyList<DownloadItem> GetAllDownloads()
        => _items.Values.OrderBy(i => i.CreatedAt).ToList();

    public IReadOnlyList<DownloadQueue> GetQueues()
        => _queues.Values.OrderBy(q => q.Name).ToList();

    public DownloadItem? GetDownload(string id)
        => _items.TryGetValue(id, out var item) ? item : null;

    public IReadOnlyList<string> GetTelemetryLog(string id)
        => _activeControllers.TryGetValue(id, out var ctrl) ? ctrl.GetTelemetryLog() : [];

    public async Task<ProbeResult> ProbeUrlAsync(string url, string? referer = null, CancellationToken ct = default, string? userAgent = null, string? cookieHeader = null)
    {
        var adapter = _networkManager.SelectAdapterForSegment(Settings.DefaultNetworkMode, Settings.PreferredNetworkIds);
        var client = _networkManager.GetHttpClientForAdapter(adapter);
        return await AdaptiveConnectionEngine.ProbeUrlAsync(
                client,
                url,
                string.IsNullOrWhiteSpace(userAgent) ? Settings.DefaultUserAgent : userAgent,
                referer,
                ct,
                cookieHeader)
            .ConfigureAwait(false);
    }

    public async Task<DownloadItem> AddDownloadAsync(
        string url,
        string? fileName = null,
        string? saveDirectory = null,
        string? tempDirectory = null,
        ConnectionMode? connectionMode = null,
        NetworkDispatchMode? networkMode = null,
        List<string>? selectedNetworkIds = null,
        string? expectedSha256 = null,
        string? queueName = null,
        string? referer = null,
        long knownTotalBytes = -1,
        bool knownSupportsRange = false,
        string? knownETag = null,
        string? knownLastModified = null,
        bool startImmediately = true,
        CancellationToken ct = default,
        string? customUserAgent = null,
        string? customCookieHeader = null)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException(Loc.Get("Str_Msg_InvalidUrl"));
        }

        string resolvedName = !string.IsNullOrWhiteSpace(fileName)
            ? FormatHelper.SanitizeFileName(fileName)
            : FormatHelper.SanitizeFileName(Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath)));

        if (string.IsNullOrWhiteSpace(Path.GetExtension(resolvedName)) && resolvedName.Length < 3)
            resolvedName = $"download_{DateTime.Now:yyyyMMdd_HHmmss}.bin";

        var category = FormatHelper.DetectCategory(resolvedName);
        string resolvedSaveDir = !string.IsNullOrWhiteSpace(saveDirectory)
            ? saveDirectory
            : Settings.OrganizeByCategoryFolders
                ? Path.Combine(Settings.DefaultDownloadDirectory, FormatHelper.GetCategoryFolderName(category))
                : Settings.DefaultDownloadDirectory;

        string resolvedTempDir = !string.IsNullOrWhiteSpace(tempDirectory)
            ? tempDirectory
            : Settings.TempAssemblyDirectory;

        Directory.CreateDirectory(resolvedSaveDir);
        Directory.CreateDirectory(resolvedTempDir);

        var mode = connectionMode ?? Settings.DefaultConnectionMode;
        var netMode = networkMode ?? Settings.DefaultNetworkMode;

        var item = new DownloadItem
        {
            Url = url.Trim(),
            FileName = resolvedName,
            Category = category,
            SaveDirectory = resolvedSaveDir,
            TempDirectory = resolvedTempDir,
            FinalFilePath = Path.Combine(resolvedSaveDir, resolvedName),
            TotalBytes = knownTotalBytes,
            SupportsRange = knownSupportsRange,
            ETag = knownETag,
            LastModified = knownLastModified,
            ConnectionMode = mode,
            TargetConnections = AdaptiveConnectionEngine.ComputeInitialConnections(mode, knownSupportsRange || knownTotalBytes <= 0, Math.Max(knownTotalBytes, 10_000_000)),
            NetworkMode = netMode,
            SelectedNetworkIds = selectedNetworkIds ?? [.. Settings.PreferredNetworkIds],
            ExpectedSha256 = string.IsNullOrWhiteSpace(expectedSha256) ? null : expectedSha256.Trim().ToLowerInvariant(),
            QueueName = string.IsNullOrWhiteSpace(queueName) ? "صف اصلی" : queueName,
            CustomReferer = string.IsNullOrWhiteSpace(referer) ? null : referer.Trim(),
            CustomUserAgent = string.IsNullOrWhiteSpace(customUserAgent) ? null : customUserAgent.Trim(),
            CustomCookieHeader = string.IsNullOrWhiteSpace(customCookieHeader) ? null : customCookieHeader.Trim(),
            Status = startImmediately ? DownloadStatus.Queued : DownloadStatus.Paused,
            CreatedAt = DateTime.Now,
            LastActivityAt = DateTime.Now
        };

        _items[item.Id] = item;
        await _database.UpsertDownloadWithSegmentsAsync(item, ct).ConfigureAwait(false);
        DownloadAdded?.Invoke(item);

        if (startImmediately)
        {
            StartDownload(item.Id);
        }

        return item;
    }

    public void StartDownload(string id)
    {
        if (!_items.TryGetValue(id, out var item))
            return;

        if (item.Status == DownloadStatus.Completed)
            return;

        if (_activeControllers.TryGetValue(id, out var existing) && existing.IsRunning)
        {
            // If the user clicked Pause then immediately clicked Resume while the old controller
            // is still finishing its cancellation flush, wait asynchronously and start cleanly!
            if (existing.IsPauseRequested)
            {
                _ = Task.Run(async () =>
                {
                    await existing.WaitForStopAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                    StartDownload(id);
                });
            }
            return;
        }

        var controller = new DownloadTaskController(
            item, Settings, _database, _networkManager, _segmentManager, _integrityService);

        controller.ProgressUpdated += updated => DownloadUpdated?.Invoke(updated);
        controller.TelemetryLogged += (dl, msg) => TelemetryLogged?.Invoke(dl, msg);
        controller.UserAlertRaised += (dl, title, msg, isErr) => UserAlertRaised?.Invoke(dl, title, msg, isErr);

        _activeControllers[id] = controller;

        _ = controller.StartAsync().ContinueWith(_ =>
        {
            // Only remove THIS exact controller instance (prevents race if user restarted quickly)
            if (_activeControllers.TryRemove(new KeyValuePair<string, DownloadTaskController>(id, controller)))
            {
                controller.Dispose();
            }
            DownloadUpdated?.Invoke(item);
            _ = TickQueuesAndSchedulesAsync();
        }, TaskScheduler.Default);
    }

    public void PauseDownload(string id)
    {
        if (_activeControllers.TryGetValue(id, out var controller))
        {
            controller.Pause();
        }
        else if (_items.TryGetValue(id, out var item) && item.Status == DownloadStatus.Queued)
        {
            item.Status = DownloadStatus.Paused;
            _ = _database.UpsertDownloadWithSegmentsAsync(item);
            DownloadUpdated?.Invoke(item);
        }
    }

    public void PauseAll()
    {
        foreach (var q in _queues.Values)
            q.IsRunning = false;

        foreach (var ctrl in _activeControllers.Values)
            ctrl.Pause();

        foreach (var item in _items.Values.Where(i => i.Status == DownloadStatus.Queued))
        {
            item.Status = DownloadStatus.Paused;
            _ = _database.UpsertDownloadWithSegmentsAsync(item);
            DownloadUpdated?.Invoke(item);
        }

        QueuesChanged?.Invoke();
    }

    public async Task RestartDownloadAsync(string id)
    {
        if (_activeControllers.TryGetValue(id, out var ctrl))
        {
            ctrl.Pause();
            await ctrl.WaitForStopAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }

        if (!_items.TryGetValue(id, out var item))
            return;

        _segmentManager.ResetTempWorkspace(item);
        item.DownloadedBytes = 0;
        item.SpeedBytesPerSec = 0;
        item.ErrorMessage = null;
        item.ComputedSha256 = null;
        item.IntegrityStatus = IntegrityState.Pending;
        item.Status = DownloadStatus.Queued;
        await _database.UpsertDownloadWithSegmentsAsync(item).ConfigureAwait(false);
        DownloadUpdated?.Invoke(item);
        StartDownload(id);
    }

    public async Task DeleteDownloadAsync(string id, bool deleteLocalFile = false)
    {
        if (_activeControllers.TryGetValue(id, out var ctrl))
        {
            ctrl.Pause();
            await ctrl.WaitForStopAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }

        if (_items.TryRemove(id, out var item))
        {
            // Clean temp segments
            FileIntegrityService.SafeDeleteDirectory(Path.Combine(item.TempDirectory, item.Id));

            if (deleteLocalFile && !string.IsNullOrWhiteSpace(item.FinalFilePath))
            {
                FileIntegrityService.SafeDeleteFile(item.FinalFilePath);
            }

            await _database.DeleteDownloadAsync(id).ConfigureAwait(false);
            DownloadRemoved?.Invoke(id);
        }
    }

    public async Task DeleteCompletedAsync()
    {
        var completedIds = _items.Values
            .Where(i => i.Status == DownloadStatus.Completed)
            .Select(i => i.Id)
            .ToList();

        foreach (var id in completedIds)
        {
            await DeleteDownloadAsync(id, deleteLocalFile: false).ConfigureAwait(false);
        }
    }

    public async Task<(bool Success, string Message, string? Sha256)> VerifyCompletedFileAsync(string id, CancellationToken ct = default)
    {
        if (!_items.TryGetValue(id, out var item))
            return (false, "آیتم یافت نشد.", null);

        if (string.IsNullOrWhiteSpace(item.FinalFilePath) || !File.Exists(item.FinalFilePath))
            return (false, "فایل نهایی در مسیر ذخیره‌سازی یافت نشد.", null);

        string sha = await FileIntegrityService.ComputeFileSha256Async(item.FinalFilePath, ct).ConfigureAwait(false);
        item.ComputedSha256 = sha;

        bool match = string.IsNullOrWhiteSpace(item.ExpectedSha256) ||
                     string.Equals(item.ExpectedSha256.Trim(), sha, StringComparison.OrdinalIgnoreCase);

        item.IntegrityStatus = match ? IntegrityState.Verified : IntegrityState.HashMismatch;
        await _database.UpsertDownloadWithSegmentsAsync(item, ct).ConfigureAwait(false);
        DownloadUpdated?.Invoke(item);

        return match
            ? (true, $"سلامت فایل تأیید شد.\nSHA-256: {sha}", sha)
            : (false, $"هشدار: SHA-256 فایل با مقدار مورد انتظار تطابق ندارد!\nمحاسبه‌شده: {sha}", sha);
    }

    public void StartQueue(string queueName)
    {
        if (_queues.TryGetValue(queueName, out var queue))
        {
            queue.IsRunning = true;
            QueuesChanged?.Invoke();
            _ = TickQueuesAndSchedulesAsync();
        }
    }

    public void StopQueue(string queueName)
    {
        if (_queues.TryGetValue(queueName, out var queue))
        {
            queue.IsRunning = false;
            foreach (var item in _items.Values.Where(i => string.Equals(i.QueueName, queueName, StringComparison.Ordinal)))
            {
                if (item.Status is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Queued)
                {
                    PauseDownload(item.Id);
                }
            }
            QueuesChanged?.Invoke();
        }
    }

    public async Task SaveQueueAsync(DownloadQueue queue)
    {
        _queues[queue.Name] = queue;
        await _database.UpsertQueueAsync(queue).ConfigureAwait(false);
        QueuesChanged?.Invoke();
    }

    public async Task SaveSettingsAsync(AppSettings newSettings)
    {
        Settings = newSettings;
        Settings.EnsureDirectoriesExist();
        _networkManager.ApplyPreferredSelection(Settings.PreferredNetworkIds);
        await _database.SaveSettingsAsync(Settings).ConfigureAwait(false);
    }

    public async Task<List<string>> GrabLinksFromWebPageAsync(string pageUrl, CancellationToken ct = default)
    {
        var results = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Uri.TryCreate(pageUrl.Trim(), UriKind.Absolute, out var baseUri))
            return [];

        using var req = new HttpRequestMessage(HttpMethod.Get, baseUri);
        req.Headers.TryAddWithoutValidation("User-Agent", Settings.DefaultUserAgent);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

        using var resp = await _networkManager.ClientPool.GetDefaultClient()
            .SendAsync(req, timeoutCts.Token)
            .ConfigureAwait(false);

        resp.EnsureSuccessStatusCode();
        string html = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);

        foreach (Match match in HrefRegex().Matches(html))
        {
            var raw = match.Groups["url"].Value.Trim();
            if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith('#') || raw.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
                continue;

            if (Uri.TryCreate(baseUri, raw, out var resolved) &&
                (resolved.Scheme == Uri.UriSchemeHttp || resolved.Scheme == Uri.UriSchemeHttps))
            {
                var ext = Path.GetExtension(resolved.AbsolutePath);
                if (!string.IsNullOrWhiteSpace(ext) && ext.Length <= 6 && !ext.Equals(".html", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".htm", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".php", StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(resolved.ToString());
                }
            }
        }

        return results.OrderBy(u => u).ToList();
    }

    private Task TickQueuesAndSchedulesAsync()
    {
        var nowTime = DateTime.Now.TimeOfDay;

        foreach (var queue in _queues.Values)
        {
            if (queue.IsScheduleEnabled &&
                TimeSpan.TryParse(queue.StartTime, out var startTs) &&
                TimeSpan.TryParse(queue.StopTime, out var stopTs))
            {
                bool inWindow = startTs <= stopTs
                    ? (nowTime >= startTs && nowTime < stopTs)
                    : (nowTime >= startTs || nowTime < stopTs);

                if (inWindow && !queue.IsRunning)
                {
                    queue.IsRunning = true;
                    QueuesChanged?.Invoke();
                }
                else if (!inWindow && queue.IsRunning && queue.StopAllOnScheduleEnd)
                {
                    StopQueue(queue.Name);
                    continue;
                }
            }

            if (!queue.IsRunning)
                continue;

            var queueItems = _items.Values
                .Where(i => string.Equals(i.QueueName, queue.Name, StringComparison.Ordinal))
                .OrderBy(i => i.CreatedAt)
                .ToList();

            int activeInQueue = queueItems.Count(i =>
                i.Status is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Assembling or DownloadStatus.Verifying);

            int slots = Math.Max(0, queue.MaxConcurrentDownloads - activeInQueue);
            if (slots <= 0)
                continue;

            foreach (var pending in queueItems.Where(i => i.Status is DownloadStatus.Queued or DownloadStatus.Paused).Take(slots))
            {
                StartDownload(pending.Id);
            }
        }

        return Task.CompletedTask;
    }

    public async Task ShutdownAsync()
    {
        _schedulerTimer.Change(Timeout.Infinite, Timeout.Infinite);
        var activeList = _activeControllers.Values.ToList();
        foreach (var ctrl in activeList)
            ctrl.Pause();

        // Wait cleanly for active workers to flush temp buffers and SQLite WAL
        await Task.WhenAll(activeList.Select(c => c.WaitForStopAsync(TimeSpan.FromSeconds(2)))).ConfigureAwait(false);
        foreach (var item in _items.Values)
        {
            if (item.Status is DownloadStatus.Downloading or DownloadStatus.Probing)
                item.Status = DownloadStatus.Paused;
            await _database.UpsertDownloadWithSegmentsAsync(item).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await ShutdownAsync().ConfigureAwait(false);
        await _schedulerTimer.DisposeAsync().ConfigureAwait(false);
        _networkManager.Dispose();
        _database.Dispose();
    }

    [GeneratedRegex("(?:href|src)\\s*=\\s*[\"'](?<url>[^\"']+)[\"']", RegexOptions.IgnoreCase)]
    private static partial Regex HrefRegex();
}
