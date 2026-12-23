using AR_DL.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AR_DL.ViewModels;

public sealed partial class NetworkAdapterViewModel : ObservableObject
{
    private readonly Action<string, bool>? _onSelectionChanged;
    private bool _suppressCallback;

    public string Id { get; }

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _description = string.Empty;
    [ObservableProperty] private string _friendlyType = string.Empty;
    [ObservableProperty] private string _localIpAddress = string.Empty;
    [ObservableProperty] private string _gatewayAddress = string.Empty;
    [ObservableProperty] private double _linkSpeedMbps;
    [ObservableProperty] private bool _isOperational;
    [ObservableProperty] private bool _hasInternetGateway;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private double _liveDownloadBytesPerSec;
    [ObservableProperty] private int _latencyMs = -1;
    [ObservableProperty] private int _activeSegmentCount;
    [ObservableProperty] private bool _isDegraded;
    [ObservableProperty] private bool _isProbingInternet;
    [ObservableProperty] private bool? _isInternetVerified;
    [ObservableProperty] private string _accentColorHex = "#38BDF8";

    public string LiveSpeedDisplay => FormatHelper.FormatSpeed(LiveDownloadBytesPerSec);
    public string LiveMbpsDisplay => FormatHelper.FormatMbps(LiveDownloadBytesPerSec);
    public string LinkSpeedDisplay => LinkSpeedMbps > 0 ? $"{LinkSpeedMbps:0} Mbps" : "نامشخص";
    public string LatencyDisplay => IsProbingInternet ? "تست..." : (LatencyMs >= 0 ? $"{LatencyMs} ms" : "—");
    public string HealthDisplay => !IsOperational ? "قطع"
        : IsProbingInternet ? "در حال تست اینترنت..."
        : IsInternetVerified == false ? "بدون دسترسی اینترنت"
        : IsDegraded ? "ناپایدار"
        : ActiveSegmentCount > 0 ? $"در حال تجمیع ({ActiveSegmentCount} قطعه)"
        : HasInternetGateway ? "آماده تجمیع" : "شبکه محلی";

    public NetworkAdapterViewModel(NetworkAdapterInfo model, Action<string, bool>? onSelectionChanged = null)
    {
        Id = model.Id;
        _onSelectionChanged = onSelectionChanged;
        SyncFrom(model);
    }

    partial void OnIsSelectedChanged(bool value)
    {
        if (!_suppressCallback)
            _onSelectionChanged?.Invoke(Id, value);
    }

    public void SyncFrom(NetworkAdapterInfo model)
    {
        _suppressCallback = true;
        try
        {
            Name = model.Name;
            Description = model.Description;
            FriendlyType = model.FriendlyType;
            LocalIpAddress = model.LocalIpAddress;
            GatewayAddress = model.GatewayAddress;
            LinkSpeedMbps = model.LinkSpeedMbps;
            IsOperational = model.IsOperational;
            HasInternetGateway = model.HasInternetGateway;
            IsSelected = model.IsSelected;
            LiveDownloadBytesPerSec = model.LiveDownloadBytesPerSec;
            LatencyMs = model.LatencyMs;
            ActiveSegmentCount = model.ActiveSegmentCount;
            IsDegraded = model.IsDegraded;
            IsProbingInternet = model.IsProbingInternet;
            IsInternetVerified = model.IsInternetVerified;
            AccentColorHex = model.AccentColorHex;
        }
        finally
        {
            _suppressCallback = false;
        }

        OnPropertyChanged(nameof(LiveSpeedDisplay));
        OnPropertyChanged(nameof(LiveMbpsDisplay));
        OnPropertyChanged(nameof(LinkSpeedDisplay));
        OnPropertyChanged(nameof(LatencyDisplay));
        OnPropertyChanged(nameof(HealthDisplay));
    }
}
