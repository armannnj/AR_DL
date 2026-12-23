namespace AR_DL.Models;

public sealed class DownloadItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Url { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public FileCategory Category { get; set; } = FileCategory.Other;
    public string SaveDirectory { get; set; } = string.Empty;
    public string TempDirectory { get; set; } = string.Empty;
    public string FinalFilePath { get; set; } = string.Empty;

    public long TotalBytes { get; set; } = -1;
    public long DownloadedBytes { get; set; }
    public double SpeedBytesPerSec { get; set; }
    public double PeakSpeedBytesPerSec { get; set; }
    public TimeSpan? EstimatedRemaining { get; set; }

    public DownloadStatus Status { get; set; } = DownloadStatus.Queued;
    public IntegrityState IntegrityStatus { get; set; } = IntegrityState.Pending;

    public bool SupportsRange { get; set; }
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public string? ContentType { get; set; }

    public ConnectionMode ConnectionMode { get; set; } = ConnectionMode.Auto;
    public int TargetConnections { get; set; } = 8;
    public int ActiveConnections { get; set; }
    public int OptimalConnections { get; set; }

    public NetworkDispatchMode NetworkMode { get; set; } = NetworkDispatchMode.AutoBonding;
    public List<string> SelectedNetworkIds { get; set; } = [];
    public string ActiveNetworksSummary { get; set; } = "پیش‌فرض";

    public string? ExpectedSha256 { get; set; }
    public string? ComputedSha256 { get; set; }

    public string QueueName { get; set; } = "صف اصلی";
    public string? CustomReferer { get; set; }
    public string? CustomUserAgent { get; set; }
    public string? CustomCookieHeader { get; set; }
    public int SpeedLimitKBps { get; set; } // 0 = unlimited

    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime LastActivityAt { get; set; } = DateTime.Now;
    public DateTime? CompletedAt { get; set; }
    public string? ErrorMessage { get; set; }
    public string? AdaptiveStatusNote { get; set; }

    public List<DownloadSegment> Segments { get; set; } = [];

    public double ProgressPercent => TotalBytes > 0
        ? Math.Clamp((double)DownloadedBytes * 100.0 / TotalBytes, 0.0, 100.0)
        : (Status == DownloadStatus.Completed ? 100.0 : 0.0);
}
