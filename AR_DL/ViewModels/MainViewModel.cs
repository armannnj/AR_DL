using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using AR_DL.Engine;
using AR_DL.Localization;
using AR_DL.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AR_DL.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly DownloadManagerService _manager;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _uiRefreshTimer;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _pendingUiUpdates = new(StringComparer.Ordinal);

    public DownloadManagerService Manager => _manager;

    public ObservableCollection<DownloadItemViewModel> Downloads { get; } = [];
    public CollectionViewSource DownloadsViewSource { get; } = new();
    public ObservableCollection<SidebarNodeViewModel> SidebarNodes { get; } = [];
    public ObservableCollection<NetworkAdapterViewModel> NetworkAdapters { get; } = [];
    public ObservableCollection<double> GlobalSpeedHistory { get; } = [];
    public ObservableCollection<string> SelectedTelemetryLog { get; } = [];

    [ObservableProperty] private DownloadItemViewModel? _selectedDownload;
    [ObservableProperty] private SidebarNodeViewModel? _selectedSidebarNode;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _quickUrlInput = string.Empty;
    [ObservableProperty] private string _statusBarMessage = Loc.Get("Str_Msg_Ready");

    [ObservableProperty] private string _globalSpeedDisplay = "0 B/s";
    [ObservableProperty] private string _globalMbpsDisplay = "0 Mbps";
    [ObservableProperty] private int _activeDownloadsCount;
    [ObservableProperty] private int _totalActiveConnections;
    [ObservableProperty] private int _activeBondingNicsCount;
    [ObservableProperty] private string _activeBondingSummary = Loc.Get("Str_Msg_DetectingNics");
    [ObservableProperty] private string _defaultConnectionModeBadge = Loc.Get("Str_Conn_Auto");
    [ObservableProperty] private bool _isMainQueueRunning;
    [ObservableProperty] private bool _isInspectorExpanded = true;
    [ObservableProperty] private int _inspectorTabIndex; // 0 = Segments, 1 = Multi-Network Bonding

    // UI dialog requests (clean MVVM callbacks handled by MainWindow)
    public event Action? RequestAddDownloadDialog;
    public event Action? RequestBrowserWindow;
    public event Action? RequestSettingsDialog;
    public event Action? RequestSchedulerDialog;
    public event Action? RequestBatchGrabberDialog;
    public event Action<DownloadItemViewModel>? RequestDetailsDialog;
    public event Action<string, string, bool>? RequestToastNotification;

    public MainViewModel(DownloadManagerService manager)
    {
        _manager = manager;
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

        DownloadsViewSource.Source = Downloads;
        DownloadsViewSource.Filter += OnFilterDownloads;

        BuildSidebarNodes();

        _manager.DownloadAdded += OnDownloadAdded;
        _manager.DownloadUpdated += OnDownloadUpdated;
        _manager.DownloadRemoved += OnDownloadRemoved;
        _manager.TelemetryLogged += OnTelemetryLogged;
        _manager.UserAlertRaised += OnUserAlertRaised;
        _manager.QueuesChanged += OnQueuesChanged;
        _manager.NetworkManager.AdaptersUpdated += OnAdaptersUpdated;
        LocalizationService.LanguageChanged += OnLanguageChanged;

        _uiRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(850) };
        _uiRefreshTimer.Tick += (_, _) => UpdateGlobalTelemetry();
    }

    private void OnLanguageChanged(LanguageOption _)
    {
        _dispatcher.BeginInvoke(() =>
        {
            var prevFilter = SelectedSidebarNode?.FilterType ?? SidebarFilterType.All;
            var prevCat = SelectedSidebarNode?.CategoryFilter;
            var prevQueue = SelectedSidebarNode?.QueueFilter;

            BuildSidebarNodes();
            SelectedSidebarNode = SidebarNodes.FirstOrDefault(n =>
                n.FilterType == prevFilter &&
                n.CategoryFilter == prevCat &&
                string.Equals(n.QueueFilter, prevQueue, StringComparison.Ordinal)) ?? SidebarNodes[0];

            UpdateSidebarCounts();
            RefreshSettingsBadges();
            foreach (var d in Downloads)
                d.RefreshLocalizedProperties();
            foreach (var nic in NetworkAdapters)
                nic.RefreshLocalizedProperties();

            SyncAdapters(_manager.NetworkManager.GetAdapters());
            StatusBarMessage = Loc.Get("Str_Msg_Ready");
        });
    }

    public async Task InitializeAsync()
    {
        await _manager.InitializeAsync();

        Downloads.Clear();
        foreach (var item in _manager.GetAllDownloads())
        {
            Downloads.Add(new DownloadItemViewModel(item));
        }

        SyncAdapters(_manager.NetworkManager.GetAdapters());
        RefreshSettingsBadges();
        UpdateSidebarCounts();
        UpdateGlobalTelemetry();
        DownloadsViewSource.View?.Refresh();

        _uiRefreshTimer.Start();

        // Background latency probe so NIC cards show real ping latency
        _ = Task.Run(() => _manager.NetworkManager.ProbeAdapterLatenciesAsync());
    }

    private void BuildSidebarNodes()
    {
        SidebarNodes.Clear();
        SidebarNodes.Add(new SidebarNodeViewModel { Title = Loc.Get("Str_Sidebar_AllDownloads"), IconGlyph = "\uE896", AccentHex = "#38BDF8", FilterType = SidebarFilterType.All, IsSelected = true });
        SidebarNodes.Add(new SidebarNodeViewModel { Title = Loc.Get("Str_Sidebar_Compressed"), IconGlyph = "\uF012", AccentHex = "#F59E0B", FilterType = SidebarFilterType.Category, CategoryFilter = FileCategory.Compressed, IsChild = true });
        SidebarNodes.Add(new SidebarNodeViewModel { Title = Loc.Get("Str_Sidebar_Documents"), IconGlyph = "\uE8A5", AccentHex = "#60A5FA", FilterType = SidebarFilterType.Category, CategoryFilter = FileCategory.Documents, IsChild = true });
        SidebarNodes.Add(new SidebarNodeViewModel { Title = Loc.Get("Str_Sidebar_Music"), IconGlyph = "\uE8D6", AccentHex = "#EC4899", FilterType = SidebarFilterType.Category, CategoryFilter = FileCategory.Music, IsChild = true });
        SidebarNodes.Add(new SidebarNodeViewModel { Title = Loc.Get("Str_Sidebar_Programs"), IconGlyph = "\uE756", AccentHex = "#A78BFA", FilterType = SidebarFilterType.Category, CategoryFilter = FileCategory.Programs, IsChild = true });
        SidebarNodes.Add(new SidebarNodeViewModel { Title = Loc.Get("Str_Sidebar_Video"), IconGlyph = "\uE714", AccentHex = "#10B981", FilterType = SidebarFilterType.Category, CategoryFilter = FileCategory.Video, IsChild = true });
        SidebarNodes.Add(new SidebarNodeViewModel { Title = Loc.Get("Str_Sidebar_Other"), IconGlyph = "\uE7C3", AccentHex = "#94A3B8", FilterType = SidebarFilterType.Category, CategoryFilter = FileCategory.Other, IsChild = true });

        SidebarNodes.Add(new SidebarNodeViewModel { Title = Loc.Get("Str_Sidebar_Unfinished"), IconGlyph = "\uE895", AccentHex = "#FBBF24", FilterType = SidebarFilterType.Unfinished });
        SidebarNodes.Add(new SidebarNodeViewModel { Title = Loc.Get("Str_Sidebar_Completed"), IconGlyph = "\uE73E", AccentHex = "#10B981", FilterType = SidebarFilterType.Completed });
        SidebarNodes.Add(new SidebarNodeViewModel { Title = Loc.Get("Str_Queue_Main"), IconGlyph = "\uE8FD", AccentHex = "#6366F1", FilterType = SidebarFilterType.Queue, QueueFilter = "صف اصلی" });
        SidebarNodes.Add(new SidebarNodeViewModel { Title = Loc.Get("Str_Queue_Night"), IconGlyph = "\uE708", AccentHex = "#8B5CF6", FilterType = SidebarFilterType.Queue, QueueFilter = "صف شبانه" });

        SelectedSidebarNode = SidebarNodes[0];
    }

    partial void OnSelectedSidebarNodeChanged(SidebarNodeViewModel? value)
    {
        foreach (var node in SidebarNodes)
            node.IsSelected = ReferenceEquals(node, value);
        DownloadsViewSource.View?.Refresh();
    }

    partial void OnSearchQueryChanged(string value)
    {
        DownloadsViewSource.View?.Refresh();
    }

    partial void OnSelectedDownloadChanged(DownloadItemViewModel? value)
    {
        SelectedTelemetryLog.Clear();
        if (value is not null)
        {
            foreach (var entry in _manager.GetTelemetryLog(value.Id))
                SelectedTelemetryLog.Add(entry);
        }

        ResumeSelectedCommand.NotifyCanExecuteChanged();
        PauseSelectedCommand.NotifyCanExecuteChanged();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
        DeleteSelectedWithFileCommand.NotifyCanExecuteChanged();
        OpenFileCommand.NotifyCanExecuteChanged();
        OpenFolderCommand.NotifyCanExecuteChanged();
        OpenDetailsCommand.NotifyCanExecuteChanged();
        VerifySha256Command.NotifyCanExecuteChanged();
    }

    private void OnFilterDownloads(object sender, FilterEventArgs e)
    {
        if (e.Item is not DownloadItemViewModel vm)
        {
            e.Accepted = false;
            return;
        }

        bool matchesNode = SelectedSidebarNode?.FilterType switch
        {
            SidebarFilterType.Category => vm.Category == SelectedSidebarNode.CategoryFilter,
            SidebarFilterType.Unfinished => vm.Status != DownloadStatus.Completed,
            SidebarFilterType.Completed => vm.Status == DownloadStatus.Completed,
            SidebarFilterType.Queue => string.Equals(vm.QueueName, SelectedSidebarNode.QueueFilter, StringComparison.Ordinal),
            _ => true
        };

        if (!matchesNode)
        {
            e.Accepted = false;
            return;
        }

        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            string q = SearchQuery.Trim();
            e.Accepted = vm.FileName.Contains(q, StringComparison.OrdinalIgnoreCase)
                         || vm.Url.Contains(q, StringComparison.OrdinalIgnoreCase)
                         || vm.QueueName.Contains(q, StringComparison.OrdinalIgnoreCase);
            return;
        }

        e.Accepted = true;
    }

    private void OnDownloadAdded(DownloadItem item)
    {
        _dispatcher.BeginInvoke(DispatcherPriority.DataBind, () =>
        {
            var vm = new DownloadItemViewModel(item);
            // Append at bottom so list & queue execution strictly match top-to-bottom order
            Downloads.Add(vm);
            SelectedDownload = vm;
            UpdateSidebarCounts();
            DownloadsViewSource.View?.Refresh();
            StatusBarMessage = Loc.Format("Str_Msg_AddedFmt", item.FileName);
        });
    }

    private void OnDownloadUpdated(DownloadItem item)
    {
        // Coalesce burst updates per download and run at Background priority so button clicks ALWAYS win!
        if (!_pendingUiUpdates.TryAdd(item.Id, 0))
            return;

        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _pendingUiUpdates.TryRemove(item.Id, out _);

            var vm = Downloads.FirstOrDefault(d => d.Id == item.Id);
            if (vm is null) return;

            var prevStatus = vm.Status;
            vm.SyncFromModel(recordSpeedSample: true);

            if (prevStatus != vm.Status)
            {
                UpdateSidebarCounts();
            }

            if (ReferenceEquals(vm, SelectedDownload))
            {
                NotifySelectionCommands();
            }
        });
    }

    private void NotifySelectionCommands()
    {
        ResumeSelectedCommand.NotifyCanExecuteChanged();
        PauseSelectedCommand.NotifyCanExecuteChanged();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
        DeleteSelectedWithFileCommand.NotifyCanExecuteChanged();
        RestartSelectedCommand.NotifyCanExecuteChanged();
        OpenFileCommand.NotifyCanExecuteChanged();
        OpenFolderCommand.NotifyCanExecuteChanged();
        OpenDetailsCommand.NotifyCanExecuteChanged();
        VerifySha256Command.NotifyCanExecuteChanged();
    }

    private void OnDownloadRemoved(string id)
    {
        _dispatcher.BeginInvoke(DispatcherPriority.DataBind, () =>
        {
            var vm = Downloads.FirstOrDefault(d => d.Id == id);
            if (vm is not null)
                Downloads.Remove(vm);
            UpdateSidebarCounts();
            NotifySelectionCommands();
        });
    }

    private void OnTelemetryLogged(DownloadItem item, string entry)
    {
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (SelectedDownload?.Id == item.Id)
            {
                SelectedTelemetryLog.Add(entry);
                while (SelectedTelemetryLog.Count > 120)
                    SelectedTelemetryLog.RemoveAt(0);
            }
        });
    }

    private void OnUserAlertRaised(DownloadItem item, string title, string message, bool isWarning)
    {
        _dispatcher.BeginInvoke(() =>
        {
            StatusBarMessage = $"{title}: {item.FileName}";
            RequestToastNotification?.Invoke(title, message, isWarning);
        });
    }

    private void OnQueuesChanged()
    {
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            IsMainQueueRunning = _manager.GetQueues().Any(q => q.IsRunning);
        });
    }

    private void OnAdaptersUpdated(IReadOnlyList<NetworkAdapterInfo> adapters)
    {
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () => SyncAdapters(adapters));
    }

    private void SyncAdapters(IReadOnlyList<NetworkAdapterInfo> adapters)
    {
        var existingById = NetworkAdapters.ToDictionary(a => a.Id, StringComparer.Ordinal);
        bool structureChanged = adapters.Count != NetworkAdapters.Count || adapters.Any(a => !existingById.ContainsKey(a.Id));

        if (structureChanged)
        {
            NetworkAdapters.Clear();
            foreach (var a in adapters)
            {
                NetworkAdapters.Add(new NetworkAdapterViewModel(a, OnAdapterToggled));
            }
        }
        else
        {
            foreach (var a in adapters)
            {
                if (existingById.TryGetValue(a.Id, out var vm))
                    vm.SyncFrom(a);
            }
        }

        var selectedInternet = adapters.Where(a => a.IsOperational && a.IsSelected).ToList();
        ActiveBondingNicsCount = selectedInternet.Count;
        ActiveBondingSummary = selectedInternet.Count switch
        {
            0 => Loc.Get("Str_Net_SystemDefault"),
            1 => $"{selectedInternet[0].Name} ({selectedInternet[0].LocalIpAddress})",
            _ => Loc.Format("Str_Msg_BondingActiveFmt", selectedInternet.Count, string.Join(" + ", selectedInternet.Select(x => x.Name)))
        };
    }

    private void OnAdapterToggled(string adapterId, bool isSelected)
    {
        _manager.NetworkManager.SetAdapterSelected(adapterId, isSelected);
        var selectedIds = _manager.NetworkManager.GetAdapters().Where(a => a.IsSelected).Select(a => a.Id).ToList();
        _manager.Settings.PreferredNetworkIds = selectedIds;
        _ = _manager.SaveSettingsAsync(_manager.Settings);
    }

    private void UpdateSidebarCounts()
    {
        foreach (var node in SidebarNodes)
        {
            node.Count = node.FilterType switch
            {
                SidebarFilterType.All => Downloads.Count,
                SidebarFilterType.Category => Downloads.Count(d => d.Category == node.CategoryFilter),
                SidebarFilterType.Unfinished => Downloads.Count(d => d.Status != DownloadStatus.Completed),
                SidebarFilterType.Completed => Downloads.Count(d => d.Status == DownloadStatus.Completed),
                SidebarFilterType.Queue => Downloads.Count(d => string.Equals(d.QueueName, node.QueueFilter, StringComparison.Ordinal)),
                _ => 0
            };
        }
    }

    private void UpdateGlobalTelemetry()
    {
        double totalSpeed = 0;
        int activeCount = 0;
        int activeConns = 0;

        foreach (var d in Downloads)
        {
            if (d.Status == DownloadStatus.Downloading)
            {
                totalSpeed += d.SpeedBytesPerSec;
                activeCount++;
                activeConns += d.ActiveConnections;
            }
            else if (d.Status is DownloadStatus.Probing or DownloadStatus.Assembling or DownloadStatus.Verifying)
            {
                activeCount++;
            }
        }

        GlobalSpeedDisplay = FormatHelper.FormatSpeed(totalSpeed);
        GlobalMbpsDisplay = FormatHelper.FormatMbps(totalSpeed);
        ActiveDownloadsCount = activeCount;
        TotalActiveConnections = activeConns;

        GlobalSpeedHistory.Add(totalSpeed);
        while (GlobalSpeedHistory.Count > 60)
            GlobalSpeedHistory.RemoveAt(0);
    }

    public void RefreshSettingsBadges()
    {
        DefaultConnectionModeBadge = FormatHelper.GetConnectionModeLabel(_manager.Settings.DefaultConnectionMode);
        IsMainQueueRunning = _manager.GetQueues().Any(q => q.IsRunning);
    }

    [RelayCommand]
    private void SelectSidebarNode(SidebarNodeViewModel? node)
    {
        if (node is not null)
            SelectedSidebarNode = node;
    }

    [RelayCommand]
    private void OpenAddUrlDialog() => RequestAddDownloadDialog?.Invoke();

    [RelayCommand]
    private void OpenBrowser() => RequestBrowserWindow?.Invoke();

    [RelayCommand]
    private async Task QuickAddUrlAsync()
    {
        if (string.IsNullOrWhiteSpace(QuickUrlInput))
        {
            RequestAddDownloadDialog?.Invoke();
            return;
        }

        try
        {
            string url = QuickUrlInput.Trim();
            await _manager.AddDownloadAsync(url, startImmediately: true);
            QuickUrlInput = string.Empty;
            StatusBarMessage = Loc.Get("Str_Msg_QuickStarted");
        }
        catch (Exception ex)
        {
            RequestToastNotification?.Invoke(Loc.Get("Str_Msg_UrlErrorTitle"), ex.Message, true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanResumeSelected))]
    private void ResumeSelected()
    {
        var target = SelectedDownload;
        if (target is null) return;

        // Instant optimistic UI response (<1ms) while engine connects in background
        target.ApplyOptimisticStatus(DownloadStatus.Probing);
        NotifySelectionCommands();
        StatusBarMessage = Loc.Format("Str_Msg_ResumedFmt", target.FileName);
        _ = Task.Run(() => _manager.StartDownload(target.Id));
    }
    private bool CanResumeSelected() => SelectedDownload?.CanResume == true;

    [RelayCommand(CanExecute = nameof(CanPauseSelected))]
    private void PauseSelected()
    {
        var target = SelectedDownload;
        if (target is null) return;

        // Instant optimistic UI response (<1ms) while sockets flush cleanly in background
        target.ApplyOptimisticStatus(DownloadStatus.Paused);
        NotifySelectionCommands();
        StatusBarMessage = Loc.Format("Str_Msg_PausedFmt", target.FileName);
        _ = Task.Run(() => _manager.PauseDownload(target.Id));
    }
    private bool CanPauseSelected() => SelectedDownload?.CanPause == true;

    [RelayCommand]
    private void PauseAll()
    {
        foreach (var d in Downloads.Where(x => x.CanPause))
            d.ApplyOptimisticStatus(DownloadStatus.Paused);
        NotifySelectionCommands();
        StatusBarMessage = Loc.Get("Str_Msg_AllPaused");
        _ = Task.Run(() => _manager.PauseAll());
    }

    [RelayCommand(CanExecute = nameof(HasSelectedDownload))]
    private void DeleteSelected()
    {
        var target = SelectedDownload;
        if (target is null) return;

        string id = target.Id;
        string name = target.FileName;
        RemoveOptimisticallyFromUi(target);
        StatusBarMessage = Loc.Format("Str_Msg_DeletedFmt", name);
        _ = Task.Run(() => _manager.DeleteDownloadAsync(id, deleteLocalFile: false));
    }

    [RelayCommand(CanExecute = nameof(HasSelectedDownload))]
    private void DeleteSelectedWithFile()
    {
        var target = SelectedDownload;
        if (target is null) return;

        string id = target.Id;
        string name = target.FileName;
        RemoveOptimisticallyFromUi(target);
        StatusBarMessage = Loc.Format("Str_Msg_DeletedWithFileFmt", name);
        _ = Task.Run(() => _manager.DeleteDownloadAsync(id, deleteLocalFile: true));
    }

    private void RemoveOptimisticallyFromUi(DownloadItemViewModel target)
    {
        int idx = Downloads.IndexOf(target);
        Downloads.Remove(target);
        if (Downloads.Count > 0 && idx >= 0)
            SelectedDownload = Downloads[Math.Min(idx, Downloads.Count - 1)];
        else
            SelectedDownload = null;
        UpdateSidebarCounts();
        NotifySelectionCommands();
    }

    [RelayCommand]
    private void DeleteCompleted()
    {
        var completed = Downloads.Where(d => d.Status == DownloadStatus.Completed).ToList();
        foreach (var c in completed)
            Downloads.Remove(c);
        UpdateSidebarCounts();
        NotifySelectionCommands();
        StatusBarMessage = Loc.Get("Str_Msg_CompletedCleared");
        _ = Task.Run(() => _manager.DeleteCompletedAsync());
    }

    [RelayCommand(CanExecute = nameof(HasSelectedDownload))]
    private void RestartSelected()
    {
        var target = SelectedDownload;
        if (target is null) return;

        string id = target.Id;
        string name = target.FileName;
        target.ApplyOptimisticStatus(DownloadStatus.Probing);
        NotifySelectionCommands();
        StatusBarMessage = Loc.Format("Str_Msg_RestartedFmt", name);
        _ = Task.Run(() => _manager.RestartDownloadAsync(id));
    }

    [RelayCommand]
    private void StartActiveQueue()
    {
        string targetQueue = SelectedSidebarNode?.FilterType == SidebarFilterType.Queue && !string.IsNullOrWhiteSpace(SelectedSidebarNode.QueueFilter)
            ? SelectedSidebarNode.QueueFilter
            : "صف اصلی";
        StatusBarMessage = Loc.Format("Str_Msg_QueueStartedFmt", Loc.QueueName(targetQueue));
        _ = Task.Run(() => _manager.StartQueue(targetQueue));
    }

    [RelayCommand]
    private void StopActiveQueue()
    {
        foreach (var d in Downloads.Where(x => x.CanPause))
            d.ApplyOptimisticStatus(DownloadStatus.Paused);
        NotifySelectionCommands();
        StatusBarMessage = Loc.Get("Str_Msg_QueuesStopped");
        _ = Task.Run(() =>
        {
            foreach (var q in _manager.GetQueues())
                _manager.StopQueue(q.Name);
        });
    }

    [RelayCommand]
    private void OpenSettings() => RequestSettingsDialog?.Invoke();

    [RelayCommand]
    private void OpenScheduler() => RequestSchedulerDialog?.Invoke();

    [RelayCommand]
    private void OpenBatchGrabber() => RequestBatchGrabberDialog?.Invoke();

    [RelayCommand(CanExecute = nameof(HasSelectedDownload))]
    private void OpenDetails()
    {
        if (SelectedDownload is not null)
            RequestDetailsDialog?.Invoke(SelectedDownload);
    }

    [RelayCommand(CanExecute = nameof(CanOpenFile))]
    private void OpenFile()
    {
        if (SelectedDownload is null || !File.Exists(SelectedDownload.FinalFilePath)) return;
        Process.Start(new ProcessStartInfo(SelectedDownload.FinalFilePath) { UseShellExecute = true });
    }
    private bool CanOpenFile() => SelectedDownload?.IsCompleted == true && !string.IsNullOrWhiteSpace(SelectedDownload.FinalFilePath);

    [RelayCommand(CanExecute = nameof(HasSelectedDownload))]
    private void OpenFolder()
    {
        if (SelectedDownload is null) return;
        if (File.Exists(SelectedDownload.FinalFilePath))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{SelectedDownload.FinalFilePath}\"") { UseShellExecute = true });
        }
        else if (Directory.Exists(SelectedDownload.SaveDirectory))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{SelectedDownload.SaveDirectory}\"") { UseShellExecute = true });
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedDownload))]
    private void CopyUrl()
    {
        if (SelectedDownload is null) return;
        Clipboard.SetText(SelectedDownload.Url);
        StatusBarMessage = Loc.Get("Str_Msg_UrlCopied");
    }

    [RelayCommand(CanExecute = nameof(HasSelectedDownload))]
    private void CopySha256()
    {
        if (SelectedDownload is null || string.IsNullOrWhiteSpace(SelectedDownload.ComputedSha256)) return;
        Clipboard.SetText(SelectedDownload.ComputedSha256);
        StatusBarMessage = Loc.Get("Str_Msg_ShaCopied");
    }

    [RelayCommand(CanExecute = nameof(CanOpenFile))]
    private async Task VerifySha256Async()
    {
        if (SelectedDownload is null) return;
        StatusBarMessage = Loc.Get("Str_Msg_VerifyingSha");
        var res = await _manager.VerifyCompletedFileAsync(SelectedDownload.Id);
        StatusBarMessage = res.Success ? Loc.Get("Str_Msg_ShaVerified") : Loc.Get("Str_Msg_ShaMismatch");
        RequestToastNotification?.Invoke(Loc.Get("Str_Msg_VerifyShaTitle"), res.Message, !res.Success);
    }

    [RelayCommand]
    private void RefreshNetworks()
    {
        StatusBarMessage = Loc.Get("Str_Msg_RefreshingNics");
        _ = Task.Run(() => _manager.NetworkManager.RefreshAdapters());
    }

    [RelayCommand]
    private async Task ProbeNetworksLatencyAsync()
    {
        StatusBarMessage = Loc.Get("Str_Msg_ProbingPing");
        await _manager.NetworkManager.ProbeAdapterLatenciesAsync();
        StatusBarMessage = Loc.Get("Str_Msg_PingDone");
    }

    [RelayCommand]
    private void ToggleInspector() => IsInspectorExpanded = !IsInspectorExpanded;

    private bool HasSelectedDownload() => SelectedDownload is not null;
}
