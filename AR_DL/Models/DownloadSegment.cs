using System.Text.Json.Serialization;

namespace AR_DL.Models;

public sealed class DownloadSegment
{
    [JsonIgnore]
    public object SyncRoot { get; } = new();

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DownloadId { get; set; } = string.Empty;
    public int Index { get; set; }
    public long StartByte { get; set; }
    public long EndByte { get; set; }
    public long DownloadedBytes { get; set; }
    public SegmentStatus Status { get; set; } = SegmentStatus.Pending;
    public string TempFilePath { get; set; } = string.Empty;
    public string? AssignedNetworkId { get; set; }
    public string AssignedNetworkName { get; set; } = "پیش‌فرض سیستم";
    public string? AssignedLocalIp { get; set; }
    public double CurrentSpeedBytesPerSec { get; set; }
    public int RetryCount { get; set; }
    public string? LastError { get; set; }

    [JsonIgnore]
    public long ExpectedLength => EndByte >= StartByte ? (EndByte - StartByte + 1) : 0;

    [JsonIgnore]
    public long CurrentPosition => StartByte + DownloadedBytes;

    [JsonIgnore]
    public long RemainingBytes => Math.Max(0, ExpectedLength - DownloadedBytes);

    [JsonIgnore]
    public bool IsFinished => ExpectedLength > 0 && DownloadedBytes >= ExpectedLength && Status == SegmentStatus.Completed;

    [JsonIgnore]
    public double ProgressPercent => ExpectedLength > 0
        ? Math.Clamp((double)DownloadedBytes * 100.0 / ExpectedLength, 0.0, 100.0)
        : 0.0;
}
