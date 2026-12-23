using AR_DL.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AR_DL.ViewModels;

public sealed partial class SegmentViewModel : ObservableObject
{
    public string Id { get; }
    public int Index { get; private set; }

    [ObservableProperty] private long _startByte;
    [ObservableProperty] private long _endByte;
    [ObservableProperty] private long _downloadedBytes;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private SegmentStatus _status;
    [ObservableProperty] private string _assignedNetworkName = "پیش‌فرض";
    [ObservableProperty] private string _assignedLocalIp = "—";
    [ObservableProperty] private double _currentSpeedBytesPerSec;
    [ObservableProperty] private int _retryCount;

    public string RangeDisplay => EndByte >= StartByte
        ? $"{FormatHelper.FormatBytes(StartByte)} → {FormatHelper.FormatBytes(EndByte)}"
        : FormatHelper.FormatBytes(DownloadedBytes);

    public string SpeedDisplay => FormatHelper.FormatSpeed(CurrentSpeedBytesPerSec);

    public string StatusDisplay => Status switch
    {
        SegmentStatus.Pending => "در انتظار",
        SegmentStatus.Connecting => "در حال اتصال",
        SegmentStatus.Downloading => "در حال دریافت",
        SegmentStatus.Paused => "متوقف",
        SegmentStatus.Completed => "کامل",
        SegmentStatus.Failed => "خطا",
        _ => Status.ToString()
    };

    public SegmentViewModel(DownloadSegment model)
    {
        Id = model.Id;
        SyncFrom(model);
    }

    public void SyncFrom(DownloadSegment model)
    {
        lock (model.SyncRoot)
        {
            Index = model.Index;
            StartByte = model.StartByte;
            EndByte = model.EndByte;
            DownloadedBytes = model.DownloadedBytes;
            ProgressPercent = model.ProgressPercent;
            Status = model.Status;
            AssignedNetworkName = string.IsNullOrWhiteSpace(model.AssignedNetworkName) ? "پیش‌فرض سیستم" : model.AssignedNetworkName;
            AssignedLocalIp = string.IsNullOrWhiteSpace(model.AssignedLocalIp) ? "—" : model.AssignedLocalIp;
            CurrentSpeedBytesPerSec = model.CurrentSpeedBytesPerSec;
            RetryCount = model.RetryCount;
        }
        OnPropertyChanged(nameof(RangeDisplay));
        OnPropertyChanged(nameof(SpeedDisplay));
        OnPropertyChanged(nameof(StatusDisplay));
    }
}
