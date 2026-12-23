using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using AR_DL.Engine;
using AR_DL.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace AR_DL.ViewModels;

public sealed record OptionItem<T>(T Value, string Label);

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
    [ObservableProperty] private string _probeSummary = "برای تشخیص حجم فایل، پشتیبانی Range و ETag دکمه بررسی لینک را بزنید.";
    [ObservableProperty] private long _probedTotalBytes = -1;
    [ObservableProperty] private bool _probedSupportsRange;
    [ObservableProperty] private string? _probedETag;
    [ObservableProperty] private string? _probedLastModified;

    public ObservableCollection<OptionItem<ConnectionMode>> ConnectionModes { get; } =
    [
        new(ConnectionMode.Auto, "Auto — تشخیص هوشمند بهترین تعداد (1 تا 32)"),
        new(ConnectionMode.Fixed8, "8 کانکشن"),
        new(ConnectionMode.Fixed16, "16 کانکشن"),
        new(ConnectionMode.Fixed24, "24 کانکشن"),
        new(ConnectionMode.Fixed32, "32 کانکشن")
    ];

    public ObservableCollection<OptionItem<NetworkDispatchMode>> NetworkModes { get; } =
    [
        new(NetworkDispatchMode.AutoBonding, "تجمیع خودکار همه شبکه‌های فعال (LAN + Wi-Fi + ...)"),
        new(NetworkDispatchMode.ManualSelection, "انتخاب دستی کارت(های) شبکه"),
        new(NetworkDispatchMode.SystemDefault, "پیش‌فرض ویندوز (بدون تجمیع)")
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
                ProbeSummary = $"دریافت‌شده از مرورگر داخلی | حجم تقریبی: {FormatHelper.FormatBytes(prefillTotalBytes)} | آماده دانلود چندکانکشنه ✓";
            }
            else
            {
                ProbeSummary = "دریافت‌شده از مرورگر داخلی AR_DL (به‌همراه کوکی و Referer نشست فعال) ✓";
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
            ProbeSummary = "لطفاً ابتدا آدرس لینک دانلود را وارد کنید.";
            return;
        }

        IsProbing = true;
        ProbeSummary = "در حال اتصال و بررسی پشتیبانی Range و ETag سرور...";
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

                string rangeText = probe.SupportsRange ? "پشتیبانی کامل از چندکانکشنه و تجمیع شبکه ✓" : "بدون پشتیبانی Range (تک‌کانکشنه)";
                ProbeSummary = $"حجم: {FormatHelper.FormatBytes(probe.ContentLength)} | {rangeText}";
            }
            else
            {
                ProbeCompleted = false;
                ProbeSummary = $"خطا در بررسی لینک: {probe.ErrorMessage}";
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
            Title = "انتخاب پوشه ذخیره فایل نهایی",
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
            Title = "انتخاب پوشه موقت و سرهم‌بندی قطعات (پیشنهاد: SSD)",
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
            MessageBox.Show("لطفاً آدرس دانلود معتبر وارد کنید.", "AR_DL", MessageBoxButton.OK, MessageBoxImage.Warning);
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
            MessageBox.Show(ex.Message, "خطا در افزودن دانلود", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private void Cancel() => RequestClose?.Invoke(false);
}
