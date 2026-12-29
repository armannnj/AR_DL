using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using AR_DL.Engine;
using AR_DL.Localization;
using AR_DL.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace AR_DL.ViewModels;

public sealed record OptionItem<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class AddDownloadViewModel : ObservableObject
{
    private readonly DownloadManagerService _manager;
    private string? _capturedUserAgent;
    private string? _capturedCookieHeader;

    [ObservableProperty] private string _url = string.Empty;
    [ObservableProperty] private string _fileName = string.Empty;
    [ObservableProperty] private string _saveDirectory = string.Empty;
    [ObservableProperty] private string _tempDirectory = string.Empty;
    [ObservableProperty] private string _referer = string.Empty;
    [ObservableProperty] private string _expectedSha256 = string.Empty;
    [ObservableProperty] private string _selectedQueue = "صف اصلی";

    [ObservableProperty] private ConnectionMode _selectedConnectionMode;
    [ObservableProperty] private NetworkDispatchMode _selectedNetworkMode;

    [ObservableProperty] private bool _isProbing;
    [ObservableProperty] private bool _probeCompleted;
    [ObservableProperty] private string _probeSummary = Loc.Get("Str_Add_ProbeDefault");
    [ObservableProperty] private long _probedTotalBytes = -1;
    [ObservableProperty] private bool _probedSupportsRange;
    [ObservableProperty] private string? _probedETag;
    [ObservableProperty] private string? _probedLastModified;

    public ObservableCollection<OptionItem<ConnectionMode>> ConnectionModes { get; } =
    [
        new(ConnectionMode.Auto, Loc.Get("Str_Conn_AutoFull")),
        new(ConnectionMode.Fixed8, Loc.Format("Str_Conn_FixedFmt", 8)),
        new(ConnectionMode.Fixed16, Loc.Format("Str_Conn_FixedFmt", 16)),
        new(ConnectionMode.Fixed24, Loc.Format("Str_Conn_FixedFmt", 24)),
        new(ConnectionMode.Fixed32, Loc.Format("Str_Conn_FixedFmt", 32))
    ];

    public ObservableCollection<OptionItem<NetworkDispatchMode>> NetworkModes { get; } =
    [
        new(NetworkDispatchMode.AutoBonding, Loc.Get("Str_Net_AutoBondingAdd")),
        new(NetworkDispatchMode.ManualSelection, Loc.Get("Str_Net_ManualFull")),
        new(NetworkDispatchMode.SystemDefault, Loc.Get("Str_Net_SystemDefaultFull"))
    ];

    public ObservableCollection<string> AvailableQueues { get; } = [];
    public ObservableCollection<NetworkAdapterViewModel> Adapters { get; } = [];

    public bool IsManualNetworkSelection => SelectedNetworkMode == NetworkDispatchMode.ManualSelection;

    public event Action<bool>? RequestClose;

    public AddDownloadViewModel(
        DownloadManagerService manager,
        string? prefillUrl = null,
        string? prefillFileName = null,
        long prefillTotalBytes = -1,
        string? prefillReferer = null,
        string? prefillUserAgent = null,
        string? prefillCookieHeader = null)
    {
        _manager = manager;
        _capturedUserAgent = prefillUserAgent;
        _capturedCookieHeader = prefillCookieHeader;

        SaveDirectory = manager.Settings.DefaultDownloadDirectory;
        TempDirectory = manager.Settings.TempAssemblyDirectory;
        SelectedConnectionMode = manager.Settings.DefaultConnectionMode;
        SelectedNetworkMode = manager.Settings.DefaultNetworkMode;

        foreach (var q in manager.GetQueues())
            AvailableQueues.Add(q.Name);
        if (AvailableQueues.Count == 0)
            AvailableQueues.Add("صف اصلی");
        SelectedQueue = AvailableQueues[0];

        foreach (var nic in manager.NetworkManager.GetAdapters())
            Adapters.Add(new NetworkAdapterViewModel(nic));

        if (!string.IsNullOrWhiteSpace(prefillUrl))
        {
            Url = prefillUrl.Trim();
            if (!string.IsNullOrWhiteSpace(prefillFileName))
                FileName = FormatHelper.SanitizeFileName(prefillFileName);
            else
                InferFileNameFromUrl(Url);

            if (!string.IsNullOrWhiteSpace(prefillReferer))
                Referer = prefillReferer;

            if (prefillTotalBytes > 0)
            {
                ProbedTotalBytes = prefillTotalBytes;
                ProbeSummary = Loc.Format("Str_Add_FromBrowserSizeFmt", FormatHelper.FormatBytes(prefillTotalBytes));
            }
            else
            {
                ProbeSummary = Loc.Get("Str_Add_FromBrowser");
            }
        }
        // Auto-paste valid HTTP(S) URL from clipboard if enabled
        else if (manager.Settings.AutoCaptureClipboardUrl)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    var clip = Clipboard.GetText().Trim();
                    if (Uri.TryCreate(clip, UriKind.Absolute, out var u) &&
                        (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
                    {
                        Url = clip;
                        InferFileNameFromUrl(clip);
                    }
                }
            }
            catch { /* clipboard locked by another process */ }
        }
    }

    partial void OnUrlChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(FileName))
            InferFileNameFromUrl(value);
    }

    partial void OnSelectedNetworkModeChanged(NetworkDispatchMode value)
    {
        OnPropertyChanged(nameof(IsManualNetworkSelection));
    }

    private void InferFileNameFromUrl(string url)
    {
        if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            var name = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
            if (!string.IsNullOrWhiteSpace(name) && name.Contains('.'))
                FileName = FormatHelper.SanitizeFileName(name);
        }
    }

    [RelayCommand]
    private async Task ProbeUrlAsync()
    {
        if (string.IsNullOrWhiteSpace(Url))
        {
            ProbeSummary = Loc.Get("Str_Add_EnterUrlFirst");
            return;
        }

        IsProbing = true;
        ProbeSummary = Loc.Get("Str_Add_Probing");
        try
        {
            var probe = await _manager.ProbeUrlAsync(Url.Trim(), Referer, userAgent: _capturedUserAgent, cookieHeader: _capturedCookieHeader);
            if (probe.Success)
            {
                ProbeCompleted = true;
                ProbedTotalBytes = probe.ContentLength;
                ProbedSupportsRange = probe.SupportsRange;
                ProbedETag = probe.ETag;
                ProbedLastModified = probe.LastModified;

                if (!string.IsNullOrWhiteSpace(probe.SuggestedFileName))
                    FileName = probe.SuggestedFileName;

                string rangeText = probe.SupportsRange ? Loc.Get("Str_Add_RangeSupported") : Loc.Get("Str_Add_RangeUnsupported");
                ProbeSummary = Loc.Format("Str_Add_ProbeResultFmt", FormatHelper.FormatBytes(probe.ContentLength), rangeText);
            }
            else
            {
                ProbeCompleted = false;
                ProbeSummary = Loc.Format("Str_Add_ProbeErrFmt", probe.ErrorMessage ?? string.Empty);
            }
        }
        finally
        {
            IsProbing = false;
        }
    }

    [RelayCommand]
    private void BrowseSaveDirectory()
    {
        var dialog = new OpenFolderDialog
        {
            Title = Loc.Get("Str_Add_BrowseSaveTitle"),
            InitialDirectory = Directory.Exists(SaveDirectory) ? SaveDirectory : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        if (dialog.ShowDialog() == true)
            SaveDirectory = dialog.FolderName;
    }

    [RelayCommand]
    private void BrowseTempDirectory()
    {
        var dialog = new OpenFolderDialog
        {
            Title = Loc.Get("Str_Add_BrowseTempTitle"),
            InitialDirectory = Directory.Exists(TempDirectory) ? TempDirectory : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        };
        if (dialog.ShowDialog() == true)
            TempDirectory = dialog.FolderName;
    }

    [RelayCommand]
    private async Task StartNowAsync() => await CommitAsync(startImmediately: true);

    [RelayCommand]
    private async Task AddToQueueAsync() => await CommitAsync(startImmediately: false);

    private async Task CommitAsync(bool startImmediately)
    {
        if (string.IsNullOrWhiteSpace(Url))
        {
            MessageBox.Show(Loc.Get("Str_Add_InvalidUrlWarn"), "AR_DL", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var selectedNics = Adapters.Where(a => a.IsSelected).Select(a => a.Id).ToList();
            await _manager.AddDownloadAsync(
                url: Url.Trim(),
                fileName: string.IsNullOrWhiteSpace(FileName) ? null : FileName.Trim(),
                saveDirectory: SaveDirectory,
                tempDirectory: TempDirectory,
                connectionMode: SelectedConnectionMode,
                networkMode: SelectedNetworkMode,
                selectedNetworkIds: selectedNics,
                expectedSha256: ExpectedSha256,
                queueName: SelectedQueue,
                referer: Referer,
                knownTotalBytes: ProbedTotalBytes,
                knownSupportsRange: ProbedSupportsRange,
                knownETag: ProbedETag,
                knownLastModified: ProbedLastModified,
                startImmediately: startImmediately,
                customUserAgent: _capturedUserAgent,
                customCookieHeader: _capturedCookieHeader);

            RequestClose?.Invoke(true);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, Loc.Get("Str_Add_ErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private void Cancel() => RequestClose?.Invoke(false);
}
