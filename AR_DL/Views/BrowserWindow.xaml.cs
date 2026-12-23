using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AR_DL.Engine;
using AR_DL.Models;
using AR_DL.ViewModels;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AR_DL.Views;

public sealed class BrowserTabItem : INotifyPropertyChanged
{
    private string _title = "New Tab";
    private string _url = "https://www.google.com";
    private bool _isLoading;
    private bool _isActive;
    private ImageSource? _favicon;

    public string Id { get; } = Guid.NewGuid().ToString("N");
    public WebView2 WebView { get; } = new();
    public bool IsInitialized { get; set; }
    public bool OpenedByNewWindow { get; set; }
    public bool HasCompletedRegularPage { get; set; }
    public BrowserTabItem? OpenerTab { get; set; }

    public string Title
    {
        get => _title;
        set { _title = value; OnPropertyChanged(); }
    }

    public string Url
    {
        get => _url;
        set { _url = value; OnPropertyChanged(); }
    }

    public bool IsLoading
    {
        get => _isLoading;
        set { _isLoading = value; OnPropertyChanged(); }
    }

    public bool IsActive
    {
        get => _isActive;
        set { _isActive = value; OnPropertyChanged(); }
    }

    public ImageSource? Favicon
    {
        get => _favicon;
        set
        {
            _favicon = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasFavicon));
        }
    }

    public bool HasFavicon => _favicon is not null;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public partial class BrowserWindow : Window
{
    private const string HomeUrl = "https://www.google.com";

    private readonly DownloadManagerService _manager;
    private readonly Action? _onBringMainToFront;
    private readonly ObservableCollection<BrowserTabItem> _tabs = [];
    private readonly ObservableCollection<BrowserBookmark> _bookmarks = [];
    private readonly Stack<string> _closedTabUrls = new();

    private CoreWebView2Environment? _sharedEnvironment;
    private BrowserTabItem? _activeTab;
    private int _interceptedCount;
    private bool _isClosed;

    public BrowserWindow(DownloadManagerService manager, Action? onBringMainToFront = null)
    {
        InitializeComponent();
        _manager = manager;
        _onBringMainToFront = onBringMainToFront;

        TabsItemsControl.ItemsSource = _tabs;
        BookmarksItemsControl.ItemsSource = _bookmarks;

        foreach (var bm in BookmarkStore.Load())
            _bookmarks.Add(bm);

        StateChanged += OnWindowStateChanged;
        Loaded += OnBrowserLoaded;
        Closed += OnBrowserClosed;
    }

    private async void OnBrowserLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            string profileDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AR_DL",
                "BrowserProfile");
            Directory.CreateDirectory(profileDir);

            var options = new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = "--enable-features=msWebOOUI,msPdfOOUI --disable-features=msSmartScreenProtection"
            };

            _sharedEnvironment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: profileDir,
                options: options);

            if (_isClosed) return;
            InitStatusOverlay.Visibility = Visibility.Collapsed;
            await CreateAndActivateTabAsync(HomeUrl);
        }
        catch (Exception ex)
        {
            InitStatusOverlay.Text = $"خطا در راه‌اندازی WebView2 Runtime:\n{ex.Message}\nلطفاً از نصب Microsoft Edge WebView2 مطمئن شوید.";
            InitStatusOverlay.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FDA4AF"));
        }
    }

    public async Task CreateAndActivateTabAsync(string initialUrl, bool openedByNewWindow = false, BrowserTabItem? openerTab = null)
    {
        if (_sharedEnvironment is null) return;

        var tab = new BrowserTabItem
        {
            Url = initialUrl,
            Title = "Loading...",
            IsLoading = true,
            OpenedByNewWindow = openedByNewWindow,
            OpenerTab = openerTab
        };

        tab.WebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 11, 15, 23);
        WebViewHostGrid.Children.Add(tab.WebView);
        _tabs.Add(tab);
        ActivateTab(tab);

        try
        {
            await tab.WebView.EnsureCoreWebView2Async(_sharedEnvironment);
            tab.IsInitialized = true;
            WireCoreWebViewEvents(tab);
            tab.WebView.CoreWebView2.Navigate(initialUrl);
        }
        catch (Exception ex)
        {
            tab.Title = "Error";
            tab.IsLoading = false;
            BrowserStatusText.Text = $"خطا در ایجاد تب: {ex.Message}";
        }
    }

    private void WireCoreWebViewEvents(BrowserTabItem tab)
    {
        var core = tab.WebView.CoreWebView2;

        // Enable Chromium's native floating bottom-left link hover preview pill just like Chrome/Edge!
        core.Settings.IsStatusBarEnabled = true;
        core.Settings.AreDevToolsEnabled = true;
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.Settings.IsZoomControlEnabled = true;
        core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Dark;

        core.DocumentTitleChanged += (_, _) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                tab.Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? tab.Url : core.DocumentTitle;
                if (ReferenceEquals(tab, _activeTab))
                {
                    Title = $"{tab.Title} — AR_DL Browser";
                    UpdateBookmarkStar();
                }
            });
        };

        // Load real site favicon into tab strip!
        core.FaviconChanged += async (_, _) =>
        {
            try
            {
                using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
                if (stream is null || stream.Length == 0) return;

                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms);
                ms.Position = 0;

                await Dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.StreamSource = ms;
                        bmp.EndInit();
                        bmp.Freeze();
                        tab.Favicon = bmp;
                    }
                    catch { }
                });
            }
            catch { }
        };

        core.SourceChanged += (_, _) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                tab.Url = core.Source;
                if (ReferenceEquals(tab, _activeTab))
                {
                    SyncToolbarWithActiveTab();
                }
            });
        };

        core.NavigationStarting += (_, args) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                tab.IsLoading = true;
                tab.Url = args.Uri;
                if (ReferenceEquals(tab, _activeTab))
                {
                    SyncToolbarWithActiveTab();
                    BrowserStatusText.Text = $"Loading {args.Uri} ...";
                }
            });
        };

        core.NavigationCompleted += (_, args) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                tab.IsLoading = false;
                if (args.IsSuccess && !string.Equals(core.Source, "about:blank", StringComparison.OrdinalIgnoreCase))
                {
                    tab.HasCompletedRegularPage = true;
                }
                if (ReferenceEquals(tab, _activeTab))
                {
                    SyncToolbarWithActiveTab();
                    BrowserStatusText.Text = args.IsSuccess
                        ? "صفحه آماده است — هر لینک دانلودی را بزنید به موتور AR_DL ارسال می‌شود."
                        : $"Navigation error ({args.WebErrorStatus})";
                }
            });
        };

        // Open target="_blank" links cleanly inside a new tab instead of spawning external popups
        core.NewWindowRequested += async (_, args) =>
        {
            args.Handled = true;
            string targetUri = args.Uri;
            if (!string.IsNullOrWhiteSpace(targetUri))
            {
                await CreateAndActivateTabAsync(targetUri, openedByNewWindow: true, openerTab: tab);
            }
        };

        // Custom right-click menu: "⚡ دانلود با موتور پرسرعت AR_DL" on any link/media!
        core.ContextMenuRequested += (_, args) =>
        {
            string? targetUrl = args.ContextMenuTarget.HasLinkUri
                ? args.ContextMenuTarget.LinkUri
                : args.ContextMenuTarget.HasSourceUri
                    ? args.ContextMenuTarget.SourceUri
                    : null;

            if (!string.IsNullOrWhiteSpace(targetUrl) &&
                (targetUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                 targetUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            {
                var customItem = core.Environment.CreateContextMenuItem(
                    "⚡ دانلود با موتور پرسرعت AR_DL",
                    null,
                    CoreWebView2ContextMenuItemKind.Command);

                customItem.CustomItemSelected += async (_, _) =>
                {
                    string? referer = core.Source;
                    string? ua = core.Settings.UserAgent;
                    string? cookies = await ExtractCookiesHeaderAsync(core, targetUrl);
                    await HandleInterceptedDownloadAsync(targetUrl, null, -1, referer, ua, cookies);
                };

                args.MenuItems.Insert(0, customItem);
            }
        };

        // CORE FEATURE: Native Chromium Download Interception (Zero Extension Needed!)
        core.DownloadStarting += async (_, args) =>
        {
            if (AutoInterceptCheckBox.IsChecked != true)
                return;

            string downloadUri = args.DownloadOperation.Uri;
            if (string.IsNullOrWhiteSpace(downloadUri) ||
                downloadUri.StartsWith("blob:", StringComparison.OrdinalIgnoreCase) ||
                downloadUri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            args.Cancel = true;
            args.Handled = true;

            string? suggestedName = string.IsNullOrWhiteSpace(args.ResultFilePath)
                ? null
                : Path.GetFileName(args.ResultFilePath);

            long totalBytes = args.DownloadOperation.TotalBytesToReceive.HasValue
                ? (long)args.DownloadOperation.TotalBytesToReceive.Value
                : -1;

            string? referer = !string.IsNullOrWhiteSpace(core.Source) &&
                              !string.Equals(core.Source, "about:blank", StringComparison.OrdinalIgnoreCase) &&
                              !string.Equals(core.Source, downloadUri, StringComparison.OrdinalIgnoreCase)
                ? core.Source
                : tab.OpenerTab?.Url;

            string? userAgent = core.Settings.UserAgent;
            string? cookieHeader = await ExtractCookiesHeaderAsync(core, downloadUri);

            await HandleInterceptedDownloadAsync(downloadUri, suggestedName, totalBytes, referer, userAgent, cookieHeader, sourceTab: tab);
        };
    }

    private static async Task<string?> ExtractCookiesHeaderAsync(CoreWebView2 core, string targetUri)
    {
        try
        {
            var cookies = await core.CookieManager.GetCookiesAsync(targetUri);
            if (cookies.Count > 0)
            {
                return string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
            }
        }
        catch { }
        return null;
    }

    private async Task HandleInterceptedDownloadAsync(
        string url,
        string? fileName,
        long totalBytes,
        string? referer,
        string? userAgent,
        string? cookieHeader,
        BrowserTabItem? sourceTab = null)
    {
        await Dispatcher.InvokeAsync(async () =>
        {
            bool instantStart = InstantStartCheckBox.IsChecked == true;

            if (instantStart)
            {
                try
                {
                    var item = await _manager.AddDownloadAsync(
                        url: url,
                        fileName: fileName,
                        referer: referer,
                        knownTotalBytes: totalBytes,
                        startImmediately: true,
                        customUserAgent: userAgent,
                        customCookieHeader: cookieHeader);

                    _interceptedCount++;
                    DownloadsBadgeText.Text = $"لیست دانلودها ({_interceptedCount})";
                    BrowserStatusText.Text = $"✓ به موتور پرسرعت AR_DL اضافه شد و دانلود آغاز گردید: {item.FileName}";
                    OpenInterceptedBtn.Visibility = Visibility.Visible;
                }
                catch (Exception ex)
                {
                    BrowserStatusText.Text = $"خطا در افزودن دانلود: {ex.Message}";
                }
            }
            else
            {
                var vm = new AddDownloadViewModel(
                    _manager,
                    prefillUrl: url,
                    prefillFileName: fileName,
                    prefillTotalBytes: totalBytes,
                    prefillReferer: referer,
                    prefillUserAgent: userAgent,
                    prefillCookieHeader: cookieHeader);

                var dlg = new AddDownloadWindow(vm) { Owner = this };
                if (dlg.ShowDialog() == true)
                {
                    _interceptedCount++;
                    DownloadsBadgeText.Text = $"لیست دانلودها ({_interceptedCount})";
                    BrowserStatusText.Text = $"✓ فایل «{vm.FileName}» به لیست دانلود AR_DL اضافه شد.";
                    OpenInterceptedBtn.Visibility = Visibility.Visible;
                }
            }

            // Clean up blank/extra download tab or navigate back so user never gets stuck on a dead download link tab!
            if (sourceTab is not null && _tabs.Contains(sourceTab))
            {
                CleanupTabAfterDownloadInterception(sourceTab, url);
            }
        });
    }

    private void CleanupTabAfterDownloadInterception(BrowserTabItem tab, string interceptedUrl)
    {
        // Case 1: Extra blank tab opened solely for the download link (e.g., target="_blank")
        bool isBlankDownloadTab = !tab.HasCompletedRegularPage &&
                                  (tab.OpenedByNewWindow ||
                                   string.Equals(tab.Title, "Loading...", StringComparison.Ordinal) ||
                                   string.Equals(tab.Title, "New Tab", StringComparison.Ordinal));

        if (isBlankDownloadTab && _tabs.Count > 1)
        {
            var returnTab = tab.OpenerTab is not null && _tabs.Contains(tab.OpenerTab)
                ? tab.OpenerTab
                : null;
            CloseTab(tab, recordHistory: false, preferredReturnTab: returnTab);
            return;
        }

        // Case 2: Download happened inside an existing tab -> stop loading and go back if sitting on the download URL
        tab.IsLoading = false;
        if (tab.IsInitialized && tab.WebView.CoreWebView2 is not null)
        {
            try { tab.WebView.CoreWebView2.Stop(); } catch { }

            string currentSource = tab.WebView.CoreWebView2.Source ?? string.Empty;
            bool stuckOnDownloadUrl = string.Equals(currentSource, interceptedUrl, StringComparison.OrdinalIgnoreCase) ||
                                      string.Equals(tab.Url, interceptedUrl, StringComparison.OrdinalIgnoreCase);

            if (stuckOnDownloadUrl && tab.WebView.CoreWebView2.CanGoBack)
            {
                tab.WebView.CoreWebView2.GoBack();
            }
            else if (!string.IsNullOrWhiteSpace(currentSource) &&
                     !string.Equals(currentSource, "about:blank", StringComparison.OrdinalIgnoreCase))
            {
                tab.Url = currentSource;
            }
        }

        if (ReferenceEquals(tab, _activeTab))
        {
            SyncToolbarWithActiveTab();
        }
    }

    private void ActivateTab(BrowserTabItem tab)
    {
        _activeTab = tab;
        foreach (var t in _tabs)
        {
            bool active = ReferenceEquals(t, tab);
            t.IsActive = active;
            t.WebView.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        }
        Title = string.IsNullOrWhiteSpace(tab.Title) ? "AR_DL Browser" : $"{tab.Title} — AR_DL Browser";
        SyncToolbarWithActiveTab();
    }

    private void CloseTab(BrowserTabItem tab, bool recordHistory = true, BrowserTabItem? preferredReturnTab = null)
    {
        int idx = _tabs.IndexOf(tab);
        if (idx < 0) return;

        if (recordHistory && !string.IsNullOrWhiteSpace(tab.Url))
            _closedTabUrls.Push(tab.Url);

        WebViewHostGrid.Children.Remove(tab.WebView);
        tab.WebView.Dispose();
        _tabs.Remove(tab);

        if (_tabs.Count == 0)
        {
            _ = CreateAndActivateTabAsync(HomeUrl);
            return;
        }

        if (ReferenceEquals(_activeTab, tab))
        {
            var nextTab = preferredReturnTab is not null && _tabs.Contains(preferredReturnTab)
                ? preferredReturnTab
                : _tabs[Math.Clamp(idx - 1, 0, _tabs.Count - 1)];
            ActivateTab(nextTab);
        }
    }

    private void SyncToolbarWithActiveTab()
    {
        if (_activeTab is null) return;

        if (!AddressBox.IsKeyboardFocusWithin)
            AddressBox.Text = _activeTab.Url;

        bool isHttps = _activeTab.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        HttpsLockIcon.Text = isHttps ? "\uE72E" : "\uE785";
        HttpsLockIcon.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(isHttps ? "#10B981" : "#F59E0B"));

        PageLoadProgress.Visibility = _activeTab.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        ReloadStopBtn.Content = _activeTab.IsLoading ? "\uE711" : "\uE72C";

        if (_activeTab.IsInitialized && _activeTab.WebView.CoreWebView2 is not null)
        {
            BackBtn.IsEnabled = _activeTab.WebView.CoreWebView2.CanGoBack;
            ForwardBtn.IsEnabled = _activeTab.WebView.CoreWebView2.CanGoForward;
            ZoomResetBtn.Content = $"{Math.Round(_activeTab.WebView.ZoomFactor * 100)}%";
        }
        else
        {
            BackBtn.IsEnabled = false;
            ForwardBtn.IsEnabled = false;
        }

        UpdateBookmarkStar();
    }

    private void UpdateBookmarkStar()
    {
        if (_activeTab is null) return;
        bool isBookmarked = _bookmarks.Any(b => string.Equals(b.Url, _activeTab.Url, StringComparison.OrdinalIgnoreCase));
        BookmarkStarBtn.Content = isBookmarked ? "\uE735" : "\uE734";
        BookmarkStarBtn.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(isBookmarked ? "#F59E0B" : "#94A3B8"));
    }

    private void NavigateActiveTab(string input)
    {
        if (_activeTab?.WebView.CoreWebView2 is null || string.IsNullOrWhiteSpace(input))
            return;

        string trimmed = input.Trim();
        string targetUrl;

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var abs) &&
            (abs.Scheme == Uri.UriSchemeHttp || abs.Scheme == Uri.UriSchemeHttps))
        {
            targetUrl = abs.ToString();
        }
        else if (!trimmed.Contains(' ') && trimmed.Contains('.') && !trimmed.StartsWith('.'))
        {
            targetUrl = "https://" + trimmed;
        }
        else
        {
            targetUrl = "https://www.google.com/search?q=" + Uri.EscapeDataString(trimmed);
        }

        _activeTab.WebView.CoreWebView2.Navigate(targetUrl);
    }

    // ==================== Chrome/Edge Single-Click Select-All Omnibox Behavior ====================
    private void OnAddressBoxPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!AddressBox.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            AddressBox.Focus();
            AddressBox.SelectAll();
        }
    }

    private void OnAddressBoxGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        OmniboxBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#38BDF8"));
        AddressBox.SelectAll();
    }

    private void OnAddressBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        OmniboxBorder.BorderBrush = (Brush)FindResource("BorderStrongBrush");
    }

    private void OnAddressBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            NavigateActiveTab(AddressBox.Text);
            _activeTab?.WebView.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (_activeTab is not null)
                AddressBox.Text = _activeTab.Url;
            _activeTab?.WebView.Focus();
            e.Handled = true;
        }
    }

    private void OnCopyUrlClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(AddressBox.Text))
        {
            Clipboard.SetText(AddressBox.Text);
            BrowserStatusText.Text = "آدرس صفحه در کلیپ‌بورد کپی شد.";
        }
    }

    private async void OnSniffPageLinksClick(object sender, RoutedEventArgs e)
    {
        if (_activeTab?.WebView.CoreWebView2 is null) return;

        try
        {
            BrowserStatusText.Text = "در حال اسکن DOM صفحه برای یافتن لینک‌های فایل، ویدیو و صدا...";
            const string script = """
                (() => {
                    const exts = ['.zip','.rar','.7z','.iso','.tar','.gz','.exe','.msi','.apk','.pdf','.mp4','.mkv','.avi','.mov','.webm','.mp3','.flac','.wav','.m3u8'];
                    const found = new Set();
                    document.querySelectorAll('a[href]').forEach(a => {
                        try {
                            const u = new URL(a.href, location.href).href;
                            const low = u.split('?')[0].toLowerCase();
                            if (exts.some(x => low.endsWith(x)) || a.hasAttribute('download')) found.add(u);
                        } catch {}
                    });
                    document.querySelectorAll('video[src], audio[src], source[src]').forEach(el => {
                        try {
                            const u = new URL(el.src, location.href).href;
                            if (u.startsWith('http')) found.add(u);
                        } catch {}
                    });
                    return Array.from(found);
                })();
                """;

            string json = await _activeTab.WebView.CoreWebView2.ExecuteScriptAsync(script);
            var urls = JsonSerializer.Deserialize<List<string>>(json) ?? [];

            if (urls.Count == 0)
            {
                BrowserStatusText.Text = "لینک فایل مستقیمی در DOM این صفحه پیدا نشد (برای فایل‌های با دکمه دانلود کافیست مستقیم روی دکمه کلیک کنید).";
                return;
            }

            BrowserStatusText.Text = $"{urls.Count} لینک قابل دانلود از صفحه استخراج شد.";
            var grabVm = new BatchGrabberViewModel(_manager, urls, _activeTab.Title);
            var grabWin = new BatchGrabberWindow(grabVm) { Owner = this };
            grabWin.ShowDialog();
        }
        catch (Exception ex)
        {
            BrowserStatusText.Text = $"خطا در استخراج لینک‌های صفحه: {ex.Message}";
        }
    }

    private async void OnNewTabClick(object sender, RoutedEventArgs e) => await CreateAndActivateTabAsync(HomeUrl);

    private void OnTabHeaderClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BrowserTabItem tab })
            ActivateTab(tab);
    }

    private void OnTabHeaderMiddleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && sender is FrameworkElement { DataContext: BrowserTabItem tab })
        {
            CloseTab(tab);
            e.Handled = true;
        }
    }

    private void OnCloseTabButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BrowserTabItem tab })
        {
            CloseTab(tab);
            e.Handled = true;
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (_activeTab?.WebView.CoreWebView2?.CanGoBack == true)
            _activeTab.WebView.CoreWebView2.GoBack();
    }

    private void OnForwardClick(object sender, RoutedEventArgs e)
    {
        if (_activeTab?.WebView.CoreWebView2?.CanGoForward == true)
            _activeTab.WebView.CoreWebView2.GoForward();
    }

    private void OnReloadOrStopClick(object sender, RoutedEventArgs e)
    {
        if (_activeTab?.WebView.CoreWebView2 is null) return;
        if (_activeTab.IsLoading)
            _activeTab.WebView.CoreWebView2.Stop();
        else
            _activeTab.WebView.CoreWebView2.Reload();
    }

    private void OnHomeClick(object sender, RoutedEventArgs e) => NavigateActiveTab(HomeUrl);

    private void OnToggleBookmarkClick(object sender, RoutedEventArgs e)
    {
        if (_activeTab is null || string.IsNullOrWhiteSpace(_activeTab.Url)) return;

        var existing = _bookmarks.FirstOrDefault(b => string.Equals(b.Url, _activeTab.Url, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            _bookmarks.Remove(existing);
            BrowserStatusText.Text = "از نشانک‌ها حذف شد.";
        }
        else
        {
            string title = string.IsNullOrWhiteSpace(_activeTab.Title) ? _activeTab.Url : _activeTab.Title;
            if (title.Length > 26) title = title[..26] + "…";
            _bookmarks.Add(new BrowserBookmark { Title = title, Url = _activeTab.Url });
            BrowserStatusText.Text = $"به نشانک‌ها اضافه شد: {title}";
        }

        BookmarkStore.Save(_bookmarks);
        UpdateBookmarkStar();
    }

    private void OnBookmarkClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BrowserBookmark bm })
            NavigateActiveTab(bm.Url);
    }

    private async void OnBookmarkOpenNewTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: BrowserBookmark bm })
            await CreateAndActivateTabAsync(bm.Url);
    }

    private void OnBookmarkDeleteClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: BrowserBookmark bm })
        {
            _bookmarks.Remove(bm);
            BookmarkStore.Save(_bookmarks);
            UpdateBookmarkStar();
        }
    }

    private void OnZoomInClick(object sender, RoutedEventArgs e)
    {
        if (_activeTab is null) return;
        _activeTab.WebView.ZoomFactor = Math.Min(2.5, _activeTab.WebView.ZoomFactor + 0.1);
        ZoomResetBtn.Content = $"{Math.Round(_activeTab.WebView.ZoomFactor * 100)}%";
    }

    private void OnZoomOutClick(object sender, RoutedEventArgs e)
    {
        if (_activeTab is null) return;
        _activeTab.WebView.ZoomFactor = Math.Max(0.5, _activeTab.WebView.ZoomFactor - 0.1);
        ZoomResetBtn.Content = $"{Math.Round(_activeTab.WebView.ZoomFactor * 100)}%";
    }

    private void OnZoomResetClick(object sender, RoutedEventArgs e)
    {
        if (_activeTab is null) return;
        _activeTab.WebView.ZoomFactor = 1.0;
        ZoomResetBtn.Content = "100%";
    }

    private void OnDevToolsClick(object sender, RoutedEventArgs e)
    {
        _activeTab?.WebView.CoreWebView2?.OpenDevToolsWindow();
    }

    private void OnShowMainDownloaderClick(object sender, RoutedEventArgs e)
    {
        _onBringMainToFront?.Invoke();
    }

    // ==================== Full Chrome/Edge Keyboard Shortcuts ====================
    private async void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;

        if (mods == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (e.Key == Key.T && _closedTabUrls.Count > 0)
            {
                await CreateAndActivateTabAsync(_closedTabUrls.Pop());
                e.Handled = true;
            }
            else if (e.Key == Key.Tab && _tabs.Count > 1 && _activeTab is not null)
            {
                int prev = (_tabs.IndexOf(_activeTab) - 1 + _tabs.Count) % _tabs.Count;
                ActivateTab(_tabs[prev]);
                e.Handled = true;
            }
            else if (e.Key == Key.R && _activeTab?.WebView.CoreWebView2 is not null)
            {
                await _activeTab.WebView.CoreWebView2.ExecuteScriptAsync("location.reload(true);");
                e.Handled = true;
            }
            return;
        }

        if (mods == ModifierKeys.Control)
        {
            if (e.Key == Key.T)
            {
                await CreateAndActivateTabAsync(HomeUrl);
                e.Handled = true;
            }
            else if ((e.Key == Key.W || e.Key == Key.F4) && _activeTab is not null)
            {
                CloseTab(_activeTab);
                e.Handled = true;
            }
            else if (e.Key == Key.L)
            {
                AddressBox.Focus();
                AddressBox.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.R)
            {
                _activeTab?.WebView.CoreWebView2?.Reload();
                e.Handled = true;
            }
            else if (e.Key == Key.D)
            {
                OnToggleBookmarkClick(sender, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key == Key.Tab && _tabs.Count > 1 && _activeTab is not null)
            {
                int next = (_tabs.IndexOf(_activeTab) + 1) % _tabs.Count;
                ActivateTab(_tabs[next]);
                e.Handled = true;
            }
            else if (e.Key is Key.OemPlus or Key.Add)
            {
                OnZoomInClick(sender, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key is Key.OemMinus or Key.Subtract)
            {
                OnZoomOutClick(sender, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key is Key.D0 or Key.NumPad0)
            {
                OnZoomResetClick(sender, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key >= Key.D1 && e.Key <= Key.D9)
            {
                int idx = e.Key - Key.D1;
                if (idx < _tabs.Count)
                {
                    ActivateTab(_tabs[idx]);
                    e.Handled = true;
                }
            }
            return;
        }

        if (mods == ModifierKeys.Alt)
        {
            if (e.SystemKey == Key.D)
            {
                AddressBox.Focus();
                AddressBox.SelectAll();
                e.Handled = true;
            }
            else if (e.SystemKey == Key.Left)
            {
                OnBackClick(sender, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.SystemKey == Key.Right)
            {
                OnForwardClick(sender, new RoutedEventArgs());
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.F5)
        {
            _activeTab?.WebView.CoreWebView2?.Reload();
            e.Handled = true;
        }
        else if (e.Key == Key.F6)
        {
            AddressBox.Focus();
            AddressBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.F12)
        {
            _activeTab?.WebView.CoreWebView2?.OpenDevToolsWindow();
            e.Handled = true;
        }
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaxRestoreClick(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        RootChromeBorder.Padding = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        MaxRestoreBtn.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    private void OnCloseWindowClick(object sender, RoutedEventArgs e) => Close();

    private void OnBrowserClosed(object? sender, EventArgs e)
    {
        _isClosed = true;
        foreach (var tab in _tabs)
        {
            try { tab.WebView.Dispose(); } catch { }
        }
        _tabs.Clear();
    }
}
