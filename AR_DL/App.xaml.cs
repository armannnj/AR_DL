using System.Windows;
using AR_DL.Engine;
using AR_DL.Engine.Network;
using AR_DL.ViewModels;

namespace AR_DL;

public partial class App : Application
{
    private DownloadManagerService? _downloadManager;
    private BrowserExtensionBridge? _extensionBridge;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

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
                $"خطای غیرمنتظره در رابط کاربری:\n{args.Exception.Message}",
                "AR_DL",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };

        // Register HKCU ardl:// URL protocol silently (no Admin needed)
        BrowserExtensionBridge.RegisterUrlProtocol();

        _downloadManager = new DownloadManagerService();
        _extensionBridge = new BrowserExtensionBridge(_downloadManager);
        _extensionBridge.Start();

        var mainVm = new MainViewModel(_downloadManager);
        var mainWindow = new MainWindow(mainVm, _extensionBridge);
        MainWindow = mainWindow;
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
