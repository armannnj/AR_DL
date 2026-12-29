using AR_DL.Localization;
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

    private NetworkAdapterInfo? _lastModel;

    public string LiveSpeedDisplay => FormatHelper.FormatSpeed(LiveDownloadBytesPerSec);
    public string LiveMbpsDisplay => FormatHelper.FormatMbps(LiveDownloadBytesPerSec);
    public string LinkSpeedDisplay => LinkSpeedMbps > 0 ? $"{LinkSpeedMbps:0} Mbps" : Loc.Get("Str_Unknown");
    public string LatencyDisplay => IsProbingInternet ? Loc.Get("Str_Nic_Testing") : (LatencyMs >= 0 ? $"{LatencyMs} ms" : "—");
    public string HealthDisplay => !IsOperational ? Loc.Get("Str_Nic_Disconnected")
        : IsProbingInternet ? Loc.Get("Str_Nic_TestingInternet")
        : IsInternetVerified == false ? Loc.Get("Str_Nic_NoInternet")
        : IsDegraded ? Loc.Get("Str_Nic_Unstable")
        : ActiveSegmentCount > 0 ? Loc.Format("Str_Nic_BondingSegmentsFmt", ActiveSegmentCount)
        : HasInternetGateway ? Loc.Get("Str_Nic_ReadyBonding") : Loc.Get("Str_Nic_LocalNetwork");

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
        _lastModel = model;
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

    public void RefreshLocalizedProperties()
    {
        if (_lastModel is not null)
            FriendlyType = _lastModel.FriendlyType;
        OnPropertyChanged(nameof(LinkSpeedDisplay));
        OnPropertyChanged(nameof(LatencyDisplay));
        OnPropertyChanged(nameof(HealthDisplay));
    }
}
