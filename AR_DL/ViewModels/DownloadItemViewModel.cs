using System.Collections.ObjectModel;
using AR_DL.Localization;
using AR_DL.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AR_DL.ViewModels;

public sealed partial class DownloadItemViewModel : ObservableObject
{
    public DownloadItem Model { get; }
    public string Id => Model.Id;

    [ObservableProperty] private string _fileName = string.Empty;
    [ObservableProperty] private string _url = string.Empty;
    [ObservableProperty] private FileCategory _category;
    [ObservableProperty] private string _saveDirectory = string.Empty;
    [ObservableProperty] private string _tempDirectory = string.Empty;
    [ObservableProperty] private string _finalFilePath = string.Empty;

    [ObservableProperty] private long _totalBytes;
    [ObservableProperty] private long _downloadedBytes;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private double _speedBytesPerSec;
    [ObservableProperty] private double _peakSpeedBytesPerSec;
    [ObservableProperty] private TimeSpan? _estimatedRemaining;

    [ObservableProperty] private DownloadStatus _status;
    [ObservableProperty] private IntegrityState _integrityStatus;
    [ObservableProperty] private bool _supportsRange;
    [ObservableProperty] private string? _eTag;
    [ObservableProperty] private string? _lastModified;

    [ObservableProperty] private ConnectionMode _connectionMode;
    [ObservableProperty] private int _targetConnections;
    [ObservableProperty] private int _activeConnections;
    [ObservableProperty] private int _optimalConnections;
    [ObservableProperty] private NetworkDispatchMode _networkMode;
    [ObservableProperty] private string _activeNetworksSummary = Loc.Get("Str_Net_DefaultShort");

    [ObservableProperty] private string? _expectedSha256;
    [ObservableProperty] private string? _computedSha256;
    [ObservableProperty] private string _queueName = "صف اصلی";
    [ObservableProperty] private DateTime _createdAt;
    [ObservableProperty] private DateTime _lastActivityAt;
    [ObservableProperty] private DateTime? _completedAt;
    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private string? _adaptiveStatusNote;

    public ObservableCollection<SegmentViewModel> Segments { get; } = [];
    public ObservableCollection<double> SpeedHistory { get; } = [];

    public string SizeDisplay => TotalBytes > 0
        ? (Status == DownloadStatus.Completed
            ? FormatHelper.FormatBytes(TotalBytes)
            : $"{FormatHelper.FormatBytes(DownloadedBytes)} / {FormatHelper.FormatBytes(TotalBytes)}")
        : (DownloadedBytes > 0 ? FormatHelper.FormatBytes(DownloadedBytes) : Loc.Get("Str_Unknown"));

    public string SpeedDisplay => Status == DownloadStatus.Downloading
        ? FormatHelper.FormatSpeed(SpeedBytesPerSec)
        : "—";

    public string SpeedMbpsDisplay => Status == DownloadStatus.Downloading
        ? FormatHelper.FormatMbps(SpeedBytesPerSec)
        : "—";

    public string EtaDisplay => Status == DownloadStatus.Downloading
        ? FormatHelper.FormatEta(EstimatedRemaining)
        : "—";

    public string StatusDisplay => Status == DownloadStatus.Downloading
        ? $"{ProgressPercent:0.0}%"
        : FormatHelper.GetStatusPersianText(Status);

    public string StatusBadgeText => FormatHelper.GetStatusPersianText(Status);

    public string ConnectionsDisplay => Status == DownloadStatus.Downloading
        ? $"{ActiveConnections}/{TargetConnections} ({(ConnectionMode == ConnectionMode.Auto ? "Auto" : $"{(int)ConnectionMode}")})"
        : FormatHelper.GetConnectionModeLabel(ConnectionMode);

    public string CategoryDisplay => FormatHelper.GetCategoryPersianName(Category);

    public string LastDateDisplay => LastActivityAt.ToString("yyyy/MM/dd HH:mm");

    public string IntegrityDisplay => IntegrityStatus switch
    {
        IntegrityState.Verified => Loc.Get("Str_Int_Verified"),
        IntegrityState.HashMismatch => Loc.Get("Str_Int_HashMismatch"),
        IntegrityState.VersionChanged => Loc.Get("Str_Int_VersionChanged"),
        IntegrityState.SegmentCorrupted => Loc.Get("Str_Int_SegmentCorrupted"),
        _ => Status == DownloadStatus.Completed ? Loc.Get("Str_Int_Completed") : Loc.Get("Str_Int_Pending")
    };

    public bool IsActive => Status is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Assembling or DownloadStatus.Verifying;
    public bool CanResume => Status is DownloadStatus.Paused or DownloadStatus.Failed or DownloadStatus.Queued or DownloadStatus.IntegrityError or DownloadStatus.WaitingForDiskSpace;
    public bool CanPause => Status is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Queued;
    public bool IsCompleted => Status == DownloadStatus.Completed;

    public DownloadItemViewModel(DownloadItem model)
    {
        Model = model;
        SyncFromModel(recordSpeedSample: false);
    }

    /// <summary>
    /// Provides instant (<1ms) UI feedback when user clicks Pause/Resume/Restart before async I/O settles.
    /// </summary>
    public void ApplyOptimisticStatus(DownloadStatus newStatus)
    {
        Status = newStatus;
        if (newStatus == DownloadStatus.Paused)
        {
            SpeedBytesPerSec = 0;
            ActiveConnections = 0;
            EstimatedRemaining = null;
        }
        else if (newStatus == DownloadStatus.Probing)
        {
            ErrorMessage = null;
        }

        OnPropertyChanged(nameof(SpeedDisplay));
        OnPropertyChanged(nameof(SpeedMbpsDisplay));
        OnPropertyChanged(nameof(EtaDisplay));
        OnPropertyChanged(nameof(StatusDisplay));
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(ConnectionsDisplay));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(IsCompleted));
    }

    public void SyncFromModel(bool recordSpeedSample = true)
    {
        FileName = Model.FileName;
        Url = Model.Url;
        Category = Model.Category;
        SaveDirectory = Model.SaveDirectory;
        TempDirectory = Model.TempDirectory;
        FinalFilePath = Model.FinalFilePath;
        TotalBytes = Model.TotalBytes;
        DownloadedBytes = Model.DownloadedBytes;
        ProgressPercent = Model.ProgressPercent;
        SpeedBytesPerSec = Model.SpeedBytesPerSec;
        PeakSpeedBytesPerSec = Model.PeakSpeedBytesPerSec;
        EstimatedRemaining = Model.EstimatedRemaining;
        Status = Model.Status;
        IntegrityStatus = Model.IntegrityStatus;
        SupportsRange = Model.SupportsRange;
        ETag = Model.ETag;
        LastModified = Model.LastModified;
        ConnectionMode = Model.ConnectionMode;
        TargetConnections = Model.TargetConnections;
        ActiveConnections = Model.ActiveConnections;
        OptimalConnections = Model.OptimalConnections;
        NetworkMode = Model.NetworkMode;
        ActiveNetworksSummary = string.IsNullOrWhiteSpace(Model.ActiveNetworksSummary) ? Loc.Get("Str_Net_DefaultShort") : Model.ActiveNetworksSummary;
        ExpectedSha256 = Model.ExpectedSha256;
        ComputedSha256 = Model.ComputedSha256;
        QueueName = Model.QueueName;
        CreatedAt = Model.CreatedAt;
        LastActivityAt = Model.LastActivityAt;
        CompletedAt = Model.CompletedAt;
        ErrorMessage = Model.ErrorMessage;
        AdaptiveStatusNote = Model.AdaptiveStatusNote;

        if (recordSpeedSample && Status == DownloadStatus.Downloading)
        {
            SpeedHistory.Add(SpeedBytesPerSec);
            while (SpeedHistory.Count > 60)
                SpeedHistory.RemoveAt(0);
        }

        // Sync segment viewmodels without recreating existing ones
        List<DownloadSegment> snapshot;
        lock (Model.Segments)
        {
            snapshot = Model.Segments.OrderBy(s => s.StartByte).ThenBy(s => s.Index).ToList();
        }

        var existingById = Segments.ToDictionary(s => s.Id, StringComparer.Ordinal);
        if (snapshot.Count != Segments.Count || snapshot.Any(s => !existingById.ContainsKey(s.Id)))
        {
            Segments.Clear();
            foreach (var seg in snapshot)
            {
                if (existingById.TryGetValue(seg.Id, out var existingVm))
                {
                    existingVm.SyncFrom(seg);
                    Segments.Add(existingVm);
                }
                else
                {
                    Segments.Add(new SegmentViewModel(seg));
                }
            }
        }
        else
        {
            foreach (var seg in snapshot)
            {
                if (existingById.TryGetValue(seg.Id, out var vm))
                    vm.SyncFrom(seg);
            }
        }

        OnPropertyChanged(nameof(SizeDisplay));
        OnPropertyChanged(nameof(SpeedDisplay));
        OnPropertyChanged(nameof(SpeedMbpsDisplay));
        OnPropertyChanged(nameof(EtaDisplay));
        OnPropertyChanged(nameof(StatusDisplay));
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(ConnectionsDisplay));
        OnPropertyChanged(nameof(CategoryDisplay));
        OnPropertyChanged(nameof(LastDateDisplay));
        OnPropertyChanged(nameof(IntegrityDisplay));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(IsCompleted));
    }

    public void RefreshLocalizedProperties()
    {
        ActiveNetworksSummary = string.IsNullOrWhiteSpace(Model.ActiveNetworksSummary) ? Loc.Get("Str_Net_DefaultShort") : Model.ActiveNetworksSummary;
        OnPropertyChanged(nameof(SizeDisplay));
        OnPropertyChanged(nameof(StatusDisplay));
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(ConnectionsDisplay));
        OnPropertyChanged(nameof(CategoryDisplay));
        OnPropertyChanged(nameof(IntegrityDisplay));
        foreach (var seg in Segments)
            seg.RefreshLocalizedProperties();
    }
}
