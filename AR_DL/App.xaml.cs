using System.Windows;
using AR_DL.Engine;
using AR_DL.Engine.Network;
using AR_DL.Localization;
using AR_DL.ViewModels;
using AR_DL.Views;

namespace AR_DL;

public partial class App : Application
{
    private DownloadManagerService? _downloadManager;
    private BrowserExtensionBridge? _extensionBridge;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Apply sensible initial language before any error dialog or window appears
        LocalizationService.ApplyLanguage(LocalizationService.DetectSystemDefaultLanguage());

        string? startupArg = e.Args.Length > 0 ? e.Args[0] : null;

        // If another AR_DL instance is already running, forward ardl:// download/focus to it and exit cleanly
        if (!string.IsNullOrWhiteSpace(startupArg) &&
            await BrowserExtensionBridge.TryForwardToRunningInstanceAsync(startupArg))
        {
            Shutdown(0);
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(
                Loc.Format("Str_Msg_UiUnhandledFmt", args.Exception.Message),
                "AR_DL",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };

        // Keep app alive across first-run LanguageSelectorWindow -> MainWindow handoff
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // Register HKCU ardl:// URL protocol silently (no Admin needed)
        BrowserExtensionBridge.RegisterUrlProtocol();

        _downloadManager = new DownloadManagerService();
        await _downloadManager.InitializeAsync();

        // First launch: prompt user to select preferred language and persist it permanently
        if (!_downloadManager.Settings.LanguageSelected || string.IsNullOrWhiteSpace(_downloadManager.Settings.LanguageCode))
        {
            string suggested = string.IsNullOrWhiteSpace(_downloadManager.Settings.LanguageCode)
                ? LocalizationService.DetectSystemDefaultLanguage()
                : _downloadManager.Settings.LanguageCode;

            var langPicker = new LanguageSelectorWindow(suggested);
            bool? confirmed = langPicker.ShowDialog();
            if (confirmed != true)
            {
                Shutdown(0);
                return;
            }

            _downloadManager.Settings.LanguageCode = langPicker.SelectedLanguageCode;
            _downloadManager.Settings.LanguageSelected = true;
            await _downloadManager.SaveSettingsAsync(_downloadManager.Settings);
            LocalizationService.ApplyLanguage(_downloadManager.Settings.LanguageCode);
        }
        else
        {
            LocalizationService.ApplyLanguage(_downloadManager.Settings.LanguageCode);
        }

        _extensionBridge = new BrowserExtensionBridge(_downloadManager);
        _extensionBridge.Start();

        var mainVm = new MainViewModel(_downloadManager);
        var mainWindow = new MainWindow(mainVm, _extensionBridge);
        MainWindow = mainWindow;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        mainWindow.Show();

        await mainVm.InitializeAsync();

        // Handle startup ardl://download?... payload if launched from Chrome/Firefox while closed
        var startupPayload = BrowserExtensionBridge.TryParseProtocolUri(startupArg);
        if (startupPayload is not null)
        {
            mainWindow.HandleExternalDownloadRequest(startupPayload);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _extensionBridge?.Dispose(); } catch { }

        if (_downloadManager is not null)
        {
            try
            {
                _downloadManager.ShutdownAsync().GetAwaiter().GetResult();
            }
            catch { /* best-effort flush on exit */ }
        }
        base.OnExit(e);
    }
}
