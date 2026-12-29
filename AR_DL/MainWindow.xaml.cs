using System.Windows;
using System.Windows.Input;
using AR_DL.Engine.Network;
using AR_DL.Localization;
using AR_DL.ViewModels;
using AR_DL.Views;

namespace AR_DL;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly BrowserExtensionBridge? _extensionBridge;
    private BrowserWindow? _browserWindow;

    public MainWindow(MainViewModel viewModel, BrowserExtensionBridge? extensionBridge = null)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _extensionBridge = extensionBridge;
        DataContext = viewModel;

        StateChanged += OnWindowStateChanged;
        Closed += (_, _) =>
        {
            LocalizationService.LanguageChanged -= OnLanguageChanged;
            _browserWindow?.Close();
        };
        LocalizationService.LanguageChanged += OnLanguageChanged;
        RefreshDataGridColumnHeaders();

        _viewModel.RequestAddDownloadDialog += OpenAddDownloadDialog;
        _viewModel.RequestBrowserWindow += OpenBrowserWindow;
        _viewModel.RequestSettingsDialog += OpenSettingsDialog;
        _viewModel.RequestSchedulerDialog += OpenSchedulerDialog;
        _viewModel.RequestBatchGrabberDialog += OpenBatchGrabberDialog;
        _viewModel.RequestDetailsDialog += OpenDetailsDialog;
        _viewModel.RequestToastNotification += (title, msg, isError) =>
        {
            MessageBox.Show(this, msg, title, MessageBoxButton.OK, isError ? MessageBoxImage.Warning : MessageBoxImage.Information);
        };

        if (_extensionBridge is not null)
        {
            _extensionBridge.DownloadRequested += payload => Dispatcher.BeginInvoke(() => HandleExternalDownloadRequest(payload));
            _extensionBridge.BatchRequested += payload => Dispatcher.BeginInvoke(() => HandleExternalBatchRequest(payload));
            _extensionBridge.FocusRequested += () => Dispatcher.BeginInvoke(BringWindowToFront);
        }
    }

    private void OnLanguageChanged(LanguageOption _)
    {
        Dispatcher.BeginInvoke(RefreshDataGridColumnHeaders);
    }

    private void RefreshDataGridColumnHeaders()
    {
        if (DownloadsGrid.Columns.Count >= 7)
        {
            DownloadsGrid.Columns[0].Header = Loc.Get("Str_Col_FileName");
            DownloadsGrid.Columns[1].Header = Loc.Get("Str_Col_Size");
            DownloadsGrid.Columns[2].Header = Loc.Get("Str_Col_StatusProgress");
            DownloadsGrid.Columns[3].Header = Loc.Get("Str_Col_Speed");
            DownloadsGrid.Columns[4].Header = Loc.Get("Str_Col_Eta");
            DownloadsGrid.Columns[5].Header = Loc.Get("Str_Col_ConnNetwork");
            DownloadsGrid.Columns[6].Header = Loc.Get("Str_Col_LastDate");
        }

        if (SegmentsGrid.Columns.Count >= 6)
        {
            SegmentsGrid.Columns[0].Header = Loc.Get("Str_SegCol_Segment");
            SegmentsGrid.Columns[1].Header = Loc.Get("Str_SegCol_ByteRange");
            SegmentsGrid.Columns[2].Header = Loc.Get("Str_SegCol_Progress");
            SegmentsGrid.Columns[3].Header = Loc.Get("Str_SegCol_Network");
            SegmentsGrid.Columns[4].Header = Loc.Get("Str_SegCol_Speed");
            SegmentsGrid.Columns[5].Header = Loc.Get("Str_SegCol_Status");
        }
    }

    public void BringWindowToFront()
    {
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public async void HandleExternalDownloadRequest(ExtensionDownloadPayload payload)
    {
        if (payload.InstantStart)
        {
            try
            {
                var item = await _viewModel.Manager.AddDownloadAsync(
                    url: payload.Url,
                    fileName: payload.FileName,
                    referer: payload.Referer,
                    knownTotalBytes: payload.TotalBytes,
                    startImmediately: true,
                    customUserAgent: payload.UserAgent,
                    customCookieHeader: payload.Cookies);
                _viewModel.StatusBarMessage = Loc.Format("Str_Msg_ExtReceivedFmt", payload.SourceBrowser ?? "Browser", item.FileName);
            }
            catch (Exception ex)
            {
                _viewModel.StatusBarMessage = Loc.Format("Str_Msg_ExtErrorFmt", ex.Message);
            }
            return;
        }

        BringWindowToFront();
        var vm = new AddDownloadViewModel(
            _viewModel.Manager,
            prefillUrl: payload.Url,
            prefillFileName: payload.FileName,
            prefillTotalBytes: payload.TotalBytes,
            prefillReferer: payload.Referer,
            prefillUserAgent: payload.UserAgent,
            prefillCookieHeader: payload.Cookies);

        var win = new AddDownloadWindow(vm) { Owner = this };
        win.ShowDialog();
    }

    private void HandleExternalBatchRequest(ExtensionBatchPayload payload)
    {
        BringWindowToFront();
        var vm = new BatchGrabberViewModel(_viewModel.Manager, payload.Urls, payload.PageTitle);
        var win = new BatchGrabberWindow(vm) { Owner = this };
        win.ShowDialog();
    }

    private void OpenAddDownloadDialog()
    {
        var vm = new AddDownloadViewModel(_viewModel.Manager);
        var win = new AddDownloadWindow(vm) { Owner = this };
        win.ShowDialog();
    }

    private void OpenBrowserWindow()
    {
        if (_browserWindow is not null && _browserWindow.IsLoaded)
        {
            if (_browserWindow.WindowState == WindowState.Minimized)
                _browserWindow.WindowState = WindowState.Normal;
            _browserWindow.Activate();
            return;
        }

        _browserWindow = new BrowserWindow(_viewModel.Manager, onBringMainToFront: () =>
        {
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
        });
        _browserWindow.Closed += (_, _) => _browserWindow = null;
        _browserWindow.Show();
    }

    private void OpenSettingsDialog()
    {
        var vm = new SettingsViewModel(_viewModel.Manager);
        var win = new SettingsWindow(vm) { Owner = this };
        if (win.ShowDialog() == true)
        {
            _viewModel.RefreshSettingsBadges();
        }
    }

    private void OpenSchedulerDialog()
    {
        var vm = new SchedulerViewModel(_viewModel.Manager);
        var win = new SchedulerWindow(vm) { Owner = this };
        win.ShowDialog();
        _viewModel.RefreshSettingsBadges();
    }

    private void OpenBatchGrabberDialog()
    {
        var vm = new BatchGrabberViewModel(_viewModel.Manager);
        var win = new BatchGrabberWindow(vm) { Owner = this };
        win.ShowDialog();
    }

    private void OpenDetailsDialog(DownloadItemViewModel itemVm)
    {
        var win = new DownloadDetailsWindow(_viewModel.Manager, itemVm) { Owner = this };
        win.Show();
    }

    private void OnDownloadRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.SelectedDownload is not null)
        {
            OpenDetailsDialog(_viewModel.SelectedDownload);
        }
    }

    private void OnQuickUrlKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel.QuickAddUrlCommand.CanExecute(null))
        {
            _viewModel.QuickAddUrlCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaxRestoreClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        RootChromeBorder.Padding = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        MaxRestoreBtn.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    private void OnExitMenuClick(object sender, RoutedEventArgs e) => Close();

    private void OnAboutClick(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            this,
            Loc.Get("Str_About_Body"),
            Loc.Get("Str_About_Title"),
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }
}
