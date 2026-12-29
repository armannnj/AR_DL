using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using AR_DL.Engine;
using AR_DL.Engine.Network;
using AR_DL.Localization;
using AR_DL.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace AR_DL.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly DownloadManagerService _manager;

    [ObservableProperty] private string _defaultDownloadDirectory = string.Empty;
    [ObservableProperty] private string _tempAssemblyDirectory = string.Empty;
    [ObservableProperty] private bool _organizeByCategoryFolders;
    [ObservableProperty] private bool _overwriteExistingFiles;

    [ObservableProperty] private ConnectionMode _defaultConnectionMode;
    [ObservableProperty] private int _maxConcurrentDownloads;
    [ObservableProperty] private int _globalSpeedLimitKBps;
    [ObservableProperty] private int _maxRetryAttempts;
    [ObservableProperty] private int _connectionTimeoutSeconds;
    [ObservableProperty] private int _bufferSizeKB;

    [ObservableProperty] private NetworkDispatchMode _defaultNetworkMode;
    [ObservableProperty] private bool _autoFailoverOnNetworkDrop;

    [ObservableProperty] private bool _verifyIntegrityAndSha256;
    [ObservableProperty] private bool _deleteTempFilesAfterAssembly;
    [ObservableProperty] private bool _strictETagValidation;

    [ObservableProperty] private string _defaultUserAgent = string.Empty;
    [ObservableProperty] private bool _autoCaptureClipboardUrl;
    [ObservableProperty] private string _selectedLanguageCode = LocalizationService.CurrentLanguageCode;

    public IReadOnlyList<LanguageOption> AvailableLanguages => LocalizationService.SupportedLanguages;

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
        new(NetworkDispatchMode.AutoBonding, Loc.Get("Str_Net_AutoBondingFull")),
        new(NetworkDispatchMode.ManualSelection, Loc.Get("Str_Net_ManualFull")),
        new(NetworkDispatchMode.SystemDefault, Loc.Get("Str_Net_SystemDefaultFull"))
    ];

    public ObservableCollection<NetworkAdapterViewModel> Adapters { get; } = [];

    public event Action<bool>? RequestClose;

    public SettingsViewModel(DownloadManagerService manager)
    {
        _manager = manager;
        var s = manager.Settings;

        DefaultDownloadDirectory = s.DefaultDownloadDirectory;
        TempAssemblyDirectory = s.TempAssemblyDirectory;
        OrganizeByCategoryFolders = s.OrganizeByCategoryFolders;
        OverwriteExistingFiles = s.OverwriteExistingFiles;

        DefaultConnectionMode = s.DefaultConnectionMode;
        MaxConcurrentDownloads = s.MaxConcurrentDownloads;
        GlobalSpeedLimitKBps = s.GlobalSpeedLimitKBps;
        MaxRetryAttempts = s.MaxRetryAttempts;
        ConnectionTimeoutSeconds = s.ConnectionTimeoutSeconds;
        BufferSizeKB = s.BufferSizeKB;

        DefaultNetworkMode = s.DefaultNetworkMode;
        AutoFailoverOnNetworkDrop = s.AutoFailoverOnNetworkDrop;

        VerifyIntegrityAndSha256 = s.VerifyIntegrityAndSha256;
        DeleteTempFilesAfterAssembly = s.DeleteTempFilesAfterAssembly;
        StrictETagValidation = s.StrictETagValidation;

        DefaultUserAgent = s.DefaultUserAgent;
        AutoCaptureClipboardUrl = s.AutoCaptureClipboardUrl;
        SelectedLanguageCode = string.IsNullOrWhiteSpace(s.LanguageCode)
            ? LocalizationService.CurrentLanguageCode
            : s.LanguageCode;

        RefreshAdaptersList();
    }

    private void RefreshAdaptersList()
    {
        Adapters.Clear();
        foreach (var nic in _manager.NetworkManager.GetAdapters())
        {
            Adapters.Add(new NetworkAdapterViewModel(nic));
        }
    }

    [RelayCommand]
    private void RefreshAdapters()
    {
        _manager.NetworkManager.RefreshAdapters();
        RefreshAdaptersList();
    }

    [RelayCommand]
    private void BrowseDefaultDownloadDir()
    {
        var dlg = new OpenFolderDialog
        {
            Title = Loc.Get("Str_Add_BrowseSaveTitle"),
            InitialDirectory = Directory.Exists(DefaultDownloadDirectory) ? DefaultDownloadDirectory : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        if (dlg.ShowDialog() == true)
            DefaultDownloadDirectory = dlg.FolderName;
    }

    [RelayCommand]
    private void BrowseTempAssemblyDir()
    {
        var dlg = new OpenFolderDialog
        {
            Title = Loc.Get("Str_Add_BrowseTempTitle"),
            InitialDirectory = Directory.Exists(TempAssemblyDirectory) ? TempAssemblyDirectory : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        };
        if (dlg.ShowDialog() == true)
            TempAssemblyDirectory = dlg.FolderName;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var defaults = new AppSettings();
        string resolvedDlDir = string.IsNullOrWhiteSpace(DefaultDownloadDirectory)
            ? defaults.DefaultDownloadDirectory
            : DefaultDownloadDirectory.Trim();
        string resolvedTempDir = string.IsNullOrWhiteSpace(TempAssemblyDirectory)
            ? defaults.TempAssemblyDirectory
            : TempAssemblyDirectory.Trim();

        var updated = new AppSettings
        {
            DefaultDownloadDirectory = resolvedDlDir,
            TempAssemblyDirectory = resolvedTempDir,
            OrganizeByCategoryFolders = OrganizeByCategoryFolders,
            OverwriteExistingFiles = OverwriteExistingFiles,
            DefaultConnectionMode = DefaultConnectionMode,
            MaxConcurrentDownloads = Math.Clamp(MaxConcurrentDownloads, 1, 10),
            GlobalSpeedLimitKBps = Math.Max(0, GlobalSpeedLimitKBps),
            MaxRetryAttempts = Math.Clamp(MaxRetryAttempts, 1, 30),
            ConnectionTimeoutSeconds = Math.Clamp(ConnectionTimeoutSeconds, 5, 120),
            BufferSizeKB = Math.Clamp(BufferSizeKB, 32, 512),
            DefaultNetworkMode = DefaultNetworkMode,
            PreferredNetworkIds = Adapters.Where(a => a.IsSelected).Select(a => a.Id).ToList(),
            AutoFailoverOnNetworkDrop = AutoFailoverOnNetworkDrop,
            VerifyIntegrityAndSha256 = VerifyIntegrityAndSha256,
            DeleteTempFilesAfterAssembly = DeleteTempFilesAfterAssembly,
            StrictETagValidation = StrictETagValidation,
            DefaultUserAgent = DefaultUserAgent.Trim(),
            AutoCaptureClipboardUrl = AutoCaptureClipboardUrl,
            LanguageCode = SelectedLanguageCode,
            LanguageSelected = true
        };

        await _manager.SaveSettingsAsync(updated);
        LocalizationService.ApplyLanguage(SelectedLanguageCode);
        RequestClose?.Invoke(true);
    }

    public string ChromeExtensionPath => BrowserExtensionBridge.ResolveExtensionsFolder("Chrome") ?? "BrowserExtensions\\Chrome";
    public string FirefoxExtensionPath => BrowserExtensionBridge.ResolveExtensionsFolder("Firefox") ?? "BrowserExtensions\\Firefox";
    public string BridgeEndpointDisplay => BrowserExtensionBridge.BridgeBaseUrl;

    [RelayCommand]
    private void OpenChromeExtensionFolder() => BrowserExtensionBridge.OpenExtensionsFolderInExplorer("Chrome");

    [RelayCommand]
    private void OpenFirefoxExtensionFolder() => BrowserExtensionBridge.OpenExtensionsFolderInExplorer("Firefox");

    [RelayCommand]
    private void RegisterProtocol()
    {
        bool ok = BrowserExtensionBridge.RegisterUrlProtocol();
        MessageBox.Show(
            ok ? Loc.Get("Str_Msg_ProtocolOk") : Loc.Get("Str_Msg_ProtocolFail"),
            Loc.Get("Str_Msg_ProtocolTitle"),
            MessageBoxButton.OK,
            ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    [RelayCommand]
    private void Cancel() => RequestClose?.Invoke(false);
}
