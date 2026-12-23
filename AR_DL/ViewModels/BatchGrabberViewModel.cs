using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using AR_DL.Engine;
using AR_DL.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace AR_DL.ViewModels;

public sealed partial class GrabbedLinkItem : ObservableObject
{
    [ObservableProperty] private bool _isSelected = true;
    public string Url { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string Extension { get; init; } = string.Empty;
    public string CategoryDisplay { get; init; } = string.Empty;
}

public sealed partial class BatchGrabberViewModel : ObservableObject
{
    private readonly DownloadManagerService _manager;

    [ObservableProperty] private string _sourcePageUrl = string.Empty;
    [ObservableProperty] private string _rawUrlList = string.Empty;
    [ObservableProperty] private string _extensionFilter = string.Empty;
    [ObservableProperty] private string _saveDirectory = string.Empty;
    [ObservableProperty] private string _selectedQueue = "صف اصلی";
    [ObservableProperty] private bool _startImmediately = true;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string _statusText = "آدرس یک صفحه وب را اسکن کنید یا لیست لینک‌ها را وارد نمایید.";

    public ObservableCollection<GrabbedLinkItem> DiscoveredLinks { get; } = [];
    public ObservableCollection<string> AvailableQueues { get; } = [];

    public event Action<bool>? RequestClose;

    public BatchGrabberViewModel(DownloadManagerService manager, IEnumerable<string>? prefilledUrls = null, string? sourceTitle = null)
    {
        _manager = manager;
        SaveDirectory = manager.Settings.DefaultDownloadDirectory;
        foreach (var q in manager.GetQueues())
            AvailableQueues.Add(q.Name);
        if (AvailableQueues.Count == 0)
            AvailableQueues.Add("صف اصلی");
        SelectedQueue = AvailableQueues[0];

        if (prefilledUrls is not null)
        {
            var list = prefilledUrls.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            PopulateLinks(list);
            StatusText = string.IsNullOrWhiteSpace(sourceTitle)
                ? $"{DiscoveredLinks.Count} لینک از مرورگر داخلی استخراج شد."
                : $"{DiscoveredLinks.Count} لینک از صفحه «{sourceTitle}» استخراج شد.";
        }
    }

    [RelayCommand]
    private async Task ScanPageAsync()
    {
        if (string.IsNullOrWhiteSpace(SourcePageUrl))
        {
            StatusText = "لطفاً آدرس صفحه وب را وارد کنید.";
            return;
        }

        IsScanning = true;
        StatusText = "در حال استخراج لینک فایل‌ها از صفحه...";
        try
        {
            var links = await _manager.GrabLinksFromWebPageAsync(SourcePageUrl);
            PopulateLinks(links);
            StatusText = $"{DiscoveredLinks.Count} لینک قابل دانلود پیدا شد.";
        }
        catch (Exception ex)
        {
            StatusText = $"خطا در اسکن صفحه: {ex.Message}";
        }
        finally
        {
            IsScanning = false;
        }
    }

    [RelayCommand]
    private void ParseRawList()
    {
        var lines = RawUrlList
            .Split(['\r', '\n', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Where(l => Uri.TryCreate(l.Trim(), UriKind.Absolute, out var u) &&
                        (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        PopulateLinks(lines);
        StatusText = $"{DiscoveredLinks.Count} لینک معتبر شناسایی شد.";
    }

    private void PopulateLinks(IEnumerable<string> urls)
    {
        DiscoveredLinks.Clear();
        var allowedExts = ExtensionFilter
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.StartsWith('.') ? e.ToLowerInvariant() : "." + e.ToLowerInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var url in urls)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) continue;
            string name = FormatHelper.SanitizeFileName(Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath)));
            string ext = Path.GetExtension(name).ToLowerInvariant();

            if (allowedExts.Count > 0 && !allowedExts.Contains(ext))
                continue;

            var cat = FormatHelper.DetectCategory(name);
            DiscoveredLinks.Add(new GrabbedLinkItem
            {
                Url = url,
                FileName = name,
                Extension = string.IsNullOrWhiteSpace(ext) ? "—" : ext,
                CategoryDisplay = FormatHelper.GetCategoryPersianName(cat),
                IsSelected = true
            });
        }
    }

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var item in DiscoveredLinks) item.IsSelected = true;
    }

    [RelayCommand]
    private void DeselectAll()
    {
        foreach (var item in DiscoveredLinks) item.IsSelected = false;
    }

    [RelayCommand]
    private void BrowseSaveDirectory()
    {
        var dlg = new OpenFolderDialog { Title = "پوشه ذخیره فایل‌های دسته‌ای" };
        if (dlg.ShowDialog() == true)
            SaveDirectory = dlg.FolderName;
    }

    [RelayCommand]
    private async Task EnqueueSelectedAsync()
    {
        var chosen = DiscoveredLinks.Where(d => d.IsSelected).ToList();
        if (chosen.Count == 0)
        {
            MessageBox.Show("هیچ لینکی انتخاب نشده است.", "AR_DL", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        foreach (var item in chosen)
        {
            await _manager.AddDownloadAsync(
                url: item.Url,
                fileName: item.FileName,
                saveDirectory: SaveDirectory,
                queueName: SelectedQueue,
                startImmediately: StartImmediately);
        }

        RequestClose?.Invoke(true);
    }

    [RelayCommand]
    private void Cancel() => RequestClose?.Invoke(false);
}
