using System.Globalization;
using System.IO;
using System.Text.Json;
using AR_DL.Models;
using Microsoft.Data.Sqlite;

namespace AR_DL.Data;

public sealed class DownloadDatabase : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _connectionString;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public string DatabasePath { get; }

    public DownloadDatabase(string? customDbPath = null)
    {
        DatabasePath = customDbPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AR_DL",
            "ar_dl.db");

        var dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        };
        _connectionString = builder.ToString();
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct = default)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var pragma = conn.CreateCommand();
        pragma.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            PRAGMA foreign_keys = ON;
            PRAGMA busy_timeout = 5000;
            """;
        await pragma.ExecuteNonQueryAsync(ct);
        return conn;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS Downloads (
                    Id TEXT PRIMARY KEY,
                    Url TEXT NOT NULL,
                    FileName TEXT NOT NULL,
                    Category INTEGER NOT NULL,
                    SaveDirectory TEXT NOT NULL,
                    TempDirectory TEXT NOT NULL,
                    FinalFilePath TEXT NOT NULL,
                    TotalBytes INTEGER NOT NULL,
                    DownloadedBytes INTEGER NOT NULL,
                    PeakSpeedBytesPerSec REAL NOT NULL DEFAULT 0,
                    Status INTEGER NOT NULL,
                    IntegrityStatus INTEGER NOT NULL DEFAULT 0,
                    SupportsRange INTEGER NOT NULL DEFAULT 0,
                    ETag TEXT,
                    LastModified TEXT,
                    ContentType TEXT,
                    ConnectionMode INTEGER NOT NULL DEFAULT 0,
                    TargetConnections INTEGER NOT NULL DEFAULT 8,
                    OptimalConnections INTEGER NOT NULL DEFAULT 0,
                    NetworkMode INTEGER NOT NULL DEFAULT 0,
                    SelectedNetworkIdsJson TEXT NOT NULL DEFAULT '[]',
                    ActiveNetworksSummary TEXT NOT NULL DEFAULT '',
                    ExpectedSha256 TEXT,
                    ComputedSha256 TEXT,
                    QueueName TEXT NOT NULL DEFAULT 'صف اصلی',
                    CustomReferer TEXT,
                    CustomUserAgent TEXT,
                    CustomCookieHeader TEXT,
                    SpeedLimitKBps INTEGER NOT NULL DEFAULT 0,
                    CreatedAt TEXT NOT NULL,
                    LastActivityAt TEXT NOT NULL,
                    CompletedAt TEXT,
                    ErrorMessage TEXT,
                    AdaptiveStatusNote TEXT
                );

                CREATE TABLE IF NOT EXISTS Segments (
                    Id TEXT PRIMARY KEY,
                    DownloadId TEXT NOT NULL,
                    SegmentIndex INTEGER NOT NULL,
                    StartByte INTEGER NOT NULL,
                    EndByte INTEGER NOT NULL,
                    DownloadedBytes INTEGER NOT NULL,
                    Status INTEGER NOT NULL,
                    TempFilePath TEXT NOT NULL,
                    AssignedNetworkId TEXT,
                    AssignedNetworkName TEXT NOT NULL DEFAULT '',
                    AssignedLocalIp TEXT,
                    RetryCount INTEGER NOT NULL DEFAULT 0,
                    FOREIGN KEY (DownloadId) REFERENCES Downloads(Id) ON DELETE CASCADE
                );

                CREATE INDEX IF NOT EXISTS IX_Segments_DownloadId ON Segments(DownloadId);

                CREATE TABLE IF NOT EXISTS Queues (
                    Name TEXT PRIMARY KEY,
                    MaxConcurrentDownloads INTEGER NOT NULL DEFAULT 2,
                    IsScheduleEnabled INTEGER NOT NULL DEFAULT 0,
                    StartTime TEXT NOT NULL DEFAULT '02:00',
                    StopTime TEXT NOT NULL DEFAULT '07:00',
                    StopAllOnScheduleEnd INTEGER NOT NULL DEFAULT 1
                );

                CREATE TABLE IF NOT EXISTS Settings (
                    Key TEXT PRIMARY KEY,
                    ValueJson TEXT NOT NULL
                );
                """;
            await cmd.ExecuteNonQueryAsync(ct);

            // Seed default queues if empty
            await using var seed = conn.CreateCommand();
            seed.CommandText = """
                INSERT OR IGNORE INTO Queues (Name, MaxConcurrentDownloads, IsScheduleEnabled, StartTime, StopTime, StopAllOnScheduleEnd)
                VALUES ('صف اصلی', 3, 0, '00:00', '23:59', 0);
                INSERT OR IGNORE INTO Queues (Name, MaxConcurrentDownloads, IsScheduleEnabled, StartTime, StopTime, StopAllOnScheduleEnd)
                VALUES ('صف شبانه', 2, 0, '02:00', '07:00', 1);
                """;
            await seed.ExecuteNonQueryAsync(ct);

            // Safe schema migration for existing DBs created before CustomCookieHeader
            try
            {
                await using var alter = conn.CreateCommand();
                alter.CommandText = "ALTER TABLE Downloads ADD COLUMN CustomCookieHeader TEXT;";
                await alter.ExecuteNonQueryAsync(ct);
            }
            catch (SqliteException)
            {
                // Column already exists
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<AppSettings> LoadSettingsAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT ValueJson FROM Settings WHERE Key = 'AppSettings';";
        var result = await cmd.ExecuteScalarAsync(ct) as string;
        if (!string.IsNullOrWhiteSpace(result))
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(result, JsonOptions);
            if (settings is not null)
            {
                settings.EnsureDirectoriesExist();
                return settings;
            }
        }

        var defaults = new AppSettings();
        defaults.EnsureDirectoriesExist();
        await SaveSettingsAsync(defaults, ct);
        return defaults;
    }

    public async Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default)
    {
        settings.EnsureDirectoriesExist();
        var json = JsonSerializer.Serialize(settings, JsonOptions);

        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO Settings (Key, ValueJson) VALUES ('AppSettings', $json)
                ON CONFLICT(Key) DO UPDATE SET ValueJson = excluded.ValueJson;
                """;
            cmd.Parameters.AddWithValue("$json", json);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<List<DownloadQueue>> LoadQueuesAsync(CancellationToken ct = default)
    {
        var queues = new List<DownloadQueue>();
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Name, MaxConcurrentDownloads, IsScheduleEnabled, StartTime, StopTime, StopAllOnScheduleEnd FROM Queues ORDER BY Name;";

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            queues.Add(new DownloadQueue
            {
                Name = reader.GetString(0),
                MaxConcurrentDownloads = reader.GetInt32(1),
                IsScheduleEnabled = reader.GetInt32(2) != 0,
                StartTime = reader.GetString(3),
                StopTime = reader.GetString(4),
                StopAllOnScheduleEnd = reader.GetInt32(5) != 0
            });
        }
        return queues;
    }

    public async Task UpsertQueueAsync(DownloadQueue queue, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO Queues (Name, MaxConcurrentDownloads, IsScheduleEnabled, StartTime, StopTime, StopAllOnScheduleEnd)
                VALUES ($name, $max, $sched, $start, $stop, $stopAll)
                ON CONFLICT(Name) DO UPDATE SET
                    MaxConcurrentDownloads = excluded.MaxConcurrentDownloads,
                    IsScheduleEnabled = excluded.IsScheduleEnabled,
                    StartTime = excluded.StartTime,
                    StopTime = excluded.StopTime,
                    StopAllOnScheduleEnd = excluded.StopAllOnScheduleEnd;
                """;
            cmd.Parameters.AddWithValue("$name", queue.Name);
            cmd.Parameters.AddWithValue("$max", Math.Clamp(queue.MaxConcurrentDownloads, 1, 10));
            cmd.Parameters.AddWithValue("$sched", queue.IsScheduleEnabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$start", queue.StartTime);
            cmd.Parameters.AddWithValue("$stop", queue.StopTime);
            cmd.Parameters.AddWithValue("$stopAll", queue.StopAllOnScheduleEnd ? 1 : 0);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<List<DownloadItem>> LoadAllDownloadsAsync(CancellationToken ct = default)
    {
        var items = new List<DownloadItem>();
        var map = new Dictionary<string, DownloadItem>(StringComparer.Ordinal);

        await using var conn = await OpenConnectionAsync(ct);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT * FROM Downloads ORDER BY CreatedAt ASC;";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var status = (DownloadStatus)reader.GetInt32(reader.GetOrdinal("Status"));
                // Crash/restart recovery: anything left mid-flight transitions cleanly to Paused
                if (status is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Assembling or DownloadStatus.Verifying)
                {
                    status = DownloadStatus.Paused;
                }

                var selectedIdsJson = reader.GetString(reader.GetOrdinal("SelectedNetworkIdsJson"));
                var selectedIds = JsonSerializer.Deserialize<List<string>>(selectedIdsJson, JsonOptions) ?? [];

                var item = new DownloadItem
                {
                    Id = reader.GetString(reader.GetOrdinal("Id")),
                    Url = reader.GetString(reader.GetOrdinal("Url")),
                    FileName = reader.GetString(reader.GetOrdinal("FileName")),
                    Category = (FileCategory)reader.GetInt32(reader.GetOrdinal("Category")),
                    SaveDirectory = reader.GetString(reader.GetOrdinal("SaveDirectory")),
                    TempDirectory = reader.GetString(reader.GetOrdinal("TempDirectory")),
                    FinalFilePath = reader.GetString(reader.GetOrdinal("FinalFilePath")),
                    TotalBytes = reader.GetInt64(reader.GetOrdinal("TotalBytes")),
                    DownloadedBytes = reader.GetInt64(reader.GetOrdinal("DownloadedBytes")),
                    PeakSpeedBytesPerSec = reader.GetDouble(reader.GetOrdinal("PeakSpeedBytesPerSec")),
                    Status = status,
                    IntegrityStatus = (IntegrityState)reader.GetInt32(reader.GetOrdinal("IntegrityStatus")),
                    SupportsRange = reader.GetInt32(reader.GetOrdinal("SupportsRange")) != 0,
                    ETag = ReadNullableString(reader, "ETag"),
                    LastModified = ReadNullableString(reader, "LastModified"),
                    ContentType = ReadNullableString(reader, "ContentType"),
                    ConnectionMode = (ConnectionMode)reader.GetInt32(reader.GetOrdinal("ConnectionMode")),
                    TargetConnections = reader.GetInt32(reader.GetOrdinal("TargetConnections")),
                    OptimalConnections = reader.GetInt32(reader.GetOrdinal("OptimalConnections")),
                    NetworkMode = (NetworkDispatchMode)reader.GetInt32(reader.GetOrdinal("NetworkMode")),
                    SelectedNetworkIds = selectedIds,
                    ActiveNetworksSummary = reader.GetString(reader.GetOrdinal("ActiveNetworksSummary")),
                    ExpectedSha256 = ReadNullableString(reader, "ExpectedSha256"),
                    ComputedSha256 = ReadNullableString(reader, "ComputedSha256"),
                    QueueName = reader.GetString(reader.GetOrdinal("QueueName")),
                    CustomReferer = ReadNullableString(reader, "CustomReferer"),
                    CustomUserAgent = ReadNullableString(reader, "CustomUserAgent"),
                    CustomCookieHeader = ReadNullableString(reader, "CustomCookieHeader"),
                    SpeedLimitKBps = reader.GetInt32(reader.GetOrdinal("SpeedLimitKBps")),
                    CreatedAt = DateTime.Parse(reader.GetString(reader.GetOrdinal("CreatedAt")), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    LastActivityAt = DateTime.Parse(reader.GetString(reader.GetOrdinal("LastActivityAt")), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    CompletedAt = ReadNullableDateTime(reader, "CompletedAt"),
                    ErrorMessage = ReadNullableString(reader, "ErrorMessage"),
                    AdaptiveStatusNote = ReadNullableString(reader, "AdaptiveStatusNote")
                };

                items.Add(item);
                map[item.Id] = item;
            }
        }

        await using (var segCmd = conn.CreateCommand())
        {
            segCmd.CommandText = "SELECT * FROM Segments ORDER BY DownloadId, SegmentIndex ASC;";
            await using var reader = await segCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var downloadId = reader.GetString(reader.GetOrdinal("DownloadId"));
                if (!map.TryGetValue(downloadId, out var owner))
                    continue;

                var segStatus = (SegmentStatus)reader.GetInt32(reader.GetOrdinal("Status"));
                if (segStatus is SegmentStatus.Downloading or SegmentStatus.Connecting)
                    segStatus = SegmentStatus.Paused;

                owner.Segments.Add(new DownloadSegment
                {
                    Id = reader.GetString(reader.GetOrdinal("Id")),
                    DownloadId = downloadId,
                    Index = reader.GetInt32(reader.GetOrdinal("SegmentIndex")),
                    StartByte = reader.GetInt64(reader.GetOrdinal("StartByte")),
                    EndByte = reader.GetInt64(reader.GetOrdinal("EndByte")),
                    DownloadedBytes = reader.GetInt64(reader.GetOrdinal("DownloadedBytes")),
                    Status = segStatus,
                    TempFilePath = reader.GetString(reader.GetOrdinal("TempFilePath")),
                    AssignedNetworkId = ReadNullableString(reader, "AssignedNetworkId"),
                    AssignedNetworkName = reader.GetString(reader.GetOrdinal("AssignedNetworkName")),
                    AssignedLocalIp = ReadNullableString(reader, "AssignedLocalIp"),
                    RetryCount = reader.GetInt32(reader.GetOrdinal("RetryCount"))
                });
            }
        }

        return items;
    }

    public async Task UpsertDownloadWithSegmentsAsync(DownloadItem item, CancellationToken ct = default)
    {
        // Snapshot segments safely before hitting DB
        List<DownloadSegment> segmentSnapshots;
        lock (item.Segments)
        {
            segmentSnapshots = item.Segments.Select(s =>
            {
                lock (s.SyncRoot)
                {
                    return new DownloadSegment
                    {
                        Id = s.Id,
                        DownloadId = s.DownloadId,
                        Index = s.Index,
                        StartByte = s.StartByte,
                        EndByte = s.EndByte,
                        DownloadedBytes = s.DownloadedBytes,
                        Status = s.Status,
                        TempFilePath = s.TempFilePath,
                        AssignedNetworkId = s.AssignedNetworkId,
                        AssignedNetworkName = s.AssignedNetworkName,
                        AssignedLocalIp = s.AssignedLocalIp,
                        RetryCount = s.RetryCount
                    };
                }
            }).ToList();
        }

        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO Downloads (
                        Id, Url, FileName, Category, SaveDirectory, TempDirectory, FinalFilePath,
                        TotalBytes, DownloadedBytes, PeakSpeedBytesPerSec, Status, IntegrityStatus,
                        SupportsRange, ETag, LastModified, ContentType, ConnectionMode, TargetConnections,
                        OptimalConnections, NetworkMode, SelectedNetworkIdsJson, ActiveNetworksSummary,
                        ExpectedSha256, ComputedSha256, QueueName, CustomReferer, CustomUserAgent, CustomCookieHeader,
                        SpeedLimitKBps, CreatedAt, LastActivityAt, CompletedAt, ErrorMessage, AdaptiveStatusNote
                    ) VALUES (
                        $id, $url, $fileName, $category, $saveDir, $tempDir, $finalPath,
                        $total, $downloaded, $peak, $status, $integrity,
                        $range, $etag, $lastMod, $ctype, $connMode, $targetConn,
                        $optConn, $netMode, $selNets, $activeNets,
                        $expSha, $compSha, $queue, $ref, $ua, $cookie,
                        $limit, $created, $lastAct, $completed, $err, $note
                    )
                    ON CONFLICT(Id) DO UPDATE SET
                        Url = excluded.Url,
                        FileName = excluded.FileName,
                        Category = excluded.Category,
                        SaveDirectory = excluded.SaveDirectory,
                        TempDirectory = excluded.TempDirectory,
                        FinalFilePath = excluded.FinalFilePath,
                        TotalBytes = excluded.TotalBytes,
                        DownloadedBytes = excluded.DownloadedBytes,
                        PeakSpeedBytesPerSec = excluded.PeakSpeedBytesPerSec,
                        Status = excluded.Status,
                        IntegrityStatus = excluded.IntegrityStatus,
                        SupportsRange = excluded.SupportsRange,
                        ETag = excluded.ETag,
                        LastModified = excluded.LastModified,
                        ContentType = excluded.ContentType,
                        ConnectionMode = excluded.ConnectionMode,
                        TargetConnections = excluded.TargetConnections,
                        OptimalConnections = excluded.OptimalConnections,
                        NetworkMode = excluded.NetworkMode,
                        SelectedNetworkIdsJson = excluded.SelectedNetworkIdsJson,
                        ActiveNetworksSummary = excluded.ActiveNetworksSummary,
                        ExpectedSha256 = excluded.ExpectedSha256,
                        ComputedSha256 = excluded.ComputedSha256,
                        QueueName = excluded.QueueName,
                        CustomReferer = excluded.CustomReferer,
                        CustomUserAgent = excluded.CustomUserAgent,
                        CustomCookieHeader = excluded.CustomCookieHeader,
                        SpeedLimitKBps = excluded.SpeedLimitKBps,
                        LastActivityAt = excluded.LastActivityAt,
                        CompletedAt = excluded.CompletedAt,
                        ErrorMessage = excluded.ErrorMessage,
                        AdaptiveStatusNote = excluded.AdaptiveStatusNote;
                    """;

                cmd.Parameters.AddWithValue("$id", item.Id);
                cmd.Parameters.AddWithValue("$url", item.Url);
                cmd.Parameters.AddWithValue("$fileName", item.FileName);
                cmd.Parameters.AddWithValue("$category", (int)item.Category);
                cmd.Parameters.AddWithValue("$saveDir", item.SaveDirectory);
                cmd.Parameters.AddWithValue("$tempDir", item.TempDirectory);
                cmd.Parameters.AddWithValue("$finalPath", item.FinalFilePath);
                cmd.Parameters.AddWithValue("$total", item.TotalBytes);
                cmd.Parameters.AddWithValue("$downloaded", item.DownloadedBytes);
                cmd.Parameters.AddWithValue("$peak", item.PeakSpeedBytesPerSec);
                cmd.Parameters.AddWithValue("$status", (int)item.Status);
                cmd.Parameters.AddWithValue("$integrity", (int)item.IntegrityStatus);
                cmd.Parameters.AddWithValue("$range", item.SupportsRange ? 1 : 0);
                cmd.Parameters.AddWithValue("$etag", (object?)item.ETag ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$lastMod", (object?)item.LastModified ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$ctype", (object?)item.ContentType ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$connMode", (int)item.ConnectionMode);
                cmd.Parameters.AddWithValue("$targetConn", item.TargetConnections);
                cmd.Parameters.AddWithValue("$optConn", item.OptimalConnections);
                cmd.Parameters.AddWithValue("$netMode", (int)item.NetworkMode);
                cmd.Parameters.AddWithValue("$selNets", JsonSerializer.Serialize(item.SelectedNetworkIds, JsonOptions));
                cmd.Parameters.AddWithValue("$activeNets", item.ActiveNetworksSummary ?? string.Empty);
                cmd.Parameters.AddWithValue("$expSha", (object?)item.ExpectedSha256 ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$compSha", (object?)item.ComputedSha256 ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$queue", item.QueueName);
                cmd.Parameters.AddWithValue("$ref", (object?)item.CustomReferer ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$ua", (object?)item.CustomUserAgent ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$cookie", (object?)item.CustomCookieHeader ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$limit", item.SpeedLimitKBps);
                cmd.Parameters.AddWithValue("$created", item.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("$lastAct", item.LastActivityAt.ToString("O", CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("$completed", item.CompletedAt.HasValue ? item.CompletedAt.Value.ToString("O", CultureInfo.InvariantCulture) : DBNull.Value);
                cmd.Parameters.AddWithValue("$err", (object?)item.ErrorMessage ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$note", (object?)item.AdaptiveStatusNote ?? DBNull.Value);

                await cmd.ExecuteNonQueryAsync(ct);
            }

            // Replace segments atomically for this download
            await using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM Segments WHERE DownloadId = $did;";
                del.Parameters.AddWithValue("$did", item.Id);
                await del.ExecuteNonQueryAsync(ct);
            }

            if (segmentSnapshots.Count > 0)
            {
                await using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO Segments (
                        Id, DownloadId, SegmentIndex, StartByte, EndByte, DownloadedBytes,
                        Status, TempFilePath, AssignedNetworkId, AssignedNetworkName, AssignedLocalIp, RetryCount
                    ) VALUES (
                        $id, $did, $idx, $start, $end, $dl,
                        $st, $path, $netId, $netName, $ip, $retry
                    );
                    """;

                var pId = ins.Parameters.Add("$id", SqliteType.Text);
                var pDid = ins.Parameters.Add("$did", SqliteType.Text);
                var pIdx = ins.Parameters.Add("$idx", SqliteType.Integer);
                var pStart = ins.Parameters.Add("$start", SqliteType.Integer);
                var pEnd = ins.Parameters.Add("$end", SqliteType.Integer);
                var pDl = ins.Parameters.Add("$dl", SqliteType.Integer);
                var pSt = ins.Parameters.Add("$st", SqliteType.Integer);
                var pPath = ins.Parameters.Add("$path", SqliteType.Text);
                var pNetId = ins.Parameters.Add("$netId", SqliteType.Text);
                var pNetName = ins.Parameters.Add("$netName", SqliteType.Text);
                var pIp = ins.Parameters.Add("$ip", SqliteType.Text);
                var pRetry = ins.Parameters.Add("$retry", SqliteType.Integer);

                foreach (var seg in segmentSnapshots)
                {
                    pId.Value = seg.Id;
                    pDid.Value = item.Id;
                    pIdx.Value = seg.Index;
                    pStart.Value = seg.StartByte;
                    pEnd.Value = seg.EndByte;
                    pDl.Value = seg.DownloadedBytes;
                    pSt.Value = (int)seg.Status;
                    pPath.Value = seg.TempFilePath;
                    pNetId.Value = (object?)seg.AssignedNetworkId ?? DBNull.Value;
                    pNetName.Value = seg.AssignedNetworkName ?? string.Empty;
                    pIp.Value = (object?)seg.AssignedLocalIp ?? DBNull.Value;
                    pRetry.Value = seg.RetryCount;
                    await ins.ExecuteNonQueryAsync(ct);
                }
            }

            await tx.CommitAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task DeleteDownloadAsync(string downloadId, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Downloads WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", downloadId);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static string? ReadNullableString(SqliteDataReader reader, string column)
    {
        var ord = reader.GetOrdinal(column);
        return reader.IsDBNull(ord) ? null : reader.GetString(ord);
    }

    private static DateTime? ReadNullableDateTime(SqliteDataReader reader, string column)
    {
        var raw = ReadNullableString(reader, column);
        return DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt) ? dt : null;
    }

    public void Dispose()
    {
        _writeLock.Dispose();
    }
}
