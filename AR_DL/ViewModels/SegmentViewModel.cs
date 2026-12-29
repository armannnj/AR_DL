using AR_DL.Localization;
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
    private DownloadSegment? _lastModel;
    [ObservableProperty] private string _assignedNetworkName = Loc.Get("Str_Net_DefaultShort");
    [ObservableProperty] private string _assignedLocalIp = "—";
    [ObservableProperty] private double _currentSpeedBytesPerSec;
    [ObservableProperty] private int _retryCount;

    public string RangeDisplay => EndByte >= StartByte
        ? $"{FormatHelper.FormatBytes(StartByte)} → {FormatHelper.FormatBytes(EndByte)}"
        : FormatHelper.FormatBytes(DownloadedBytes);

    public string SpeedDisplay => FormatHelper.FormatSpeed(CurrentSpeedBytesPerSec);

    public string StatusDisplay => Status switch
    {
        SegmentStatus.Pending => Loc.Get("Str_Seg_Pending"),
        SegmentStatus.Connecting => Loc.Get("Str_Seg_Connecting"),
        SegmentStatus.Downloading => Loc.Get("Str_Seg_Downloading"),
        SegmentStatus.Paused => Loc.Get("Str_Seg_Paused"),
        SegmentStatus.Completed => Loc.Get("Str_Seg_Completed"),
        SegmentStatus.Failed => Loc.Get("Str_Seg_Failed"),
        _ => Status.ToString()
    };

    public SegmentViewModel(DownloadSegment model)
    {
        Id = model.Id;
        SyncFrom(model);
    }

    public void SyncFrom(DownloadSegment model)
    {
        _lastModel = model;
        lock (model.SyncRoot)
        {
            Index = model.Index;
            StartByte = model.StartByte;
            EndByte = model.EndByte;
            DownloadedBytes = model.DownloadedBytes;
            ProgressPercent = model.ProgressPercent;
            Status = model.Status;
            AssignedNetworkName = string.IsNullOrWhiteSpace(model.AssignedNetworkName) ? Loc.Get("Str_Net_SystemDefaultShort") : model.AssignedNetworkName;
            AssignedLocalIp = string.IsNullOrWhiteSpace(model.AssignedLocalIp) ? "—" : model.AssignedLocalIp;
            CurrentSpeedBytesPerSec = model.CurrentSpeedBytesPerSec;
            RetryCount = model.RetryCount;
        }
        OnPropertyChanged(nameof(RangeDisplay));
        OnPropertyChanged(nameof(SpeedDisplay));
        OnPropertyChanged(nameof(StatusDisplay));
    }

    public void RefreshLocalizedProperties()
    {
        if (_lastModel is not null && string.IsNullOrWhiteSpace(_lastModel.AssignedNetworkName))
            AssignedNetworkName = Loc.Get("Str_Net_SystemDefaultShort");
        OnPropertyChanged(nameof(StatusDisplay));
    }
}
