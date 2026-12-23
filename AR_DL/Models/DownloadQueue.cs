namespace AR_DL.Models;

public sealed class DownloadQueue
{
    public string Name { get; set; } = "صف اصلی";
    public int MaxConcurrentDownloads { get; set; } = 2;
    public bool IsScheduleEnabled { get; set; }
    public string StartTime { get; set; } = "02:00";
    public string StopTime { get; set; } = "07:00";
    public bool IsRunning { get; set; }
    public bool StopAllOnScheduleEnd { get; set; } = true;
}
