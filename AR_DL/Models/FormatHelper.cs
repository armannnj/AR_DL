using System.IO;

namespace AR_DL.Models;

public static class FormatHelper
{
    private static readonly string[] CompressedExts = [".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".iso", ".cab", ".zst"];
    private static readonly string[] DocumentExts = [".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".csv", ".md", ".epub", ".rtf"];
    private static readonly string[] MusicExts = [".mp3", ".flac", ".wav", ".aac", ".ogg", ".m4a", ".wma", ".opus"];
    private static readonly string[] ProgramExts = [".exe", ".msi", ".msix", ".appx", ".apk", ".dmg", ".deb", ".rpm", ".bat", ".ps1"];
    private static readonly string[] VideoExts = [".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".ts"];

    public static FileCategory DetectCategory(string fileName)
    {
        var ext = Path.GetExtension(fileName)?.ToLowerInvariant() ?? string.Empty;
        if (CompressedExts.Contains(ext)) return FileCategory.Compressed;
        if (DocumentExts.Contains(ext)) return FileCategory.Documents;
        if (MusicExts.Contains(ext)) return FileCategory.Music;
        if (ProgramExts.Contains(ext)) return FileCategory.Programs;
        if (VideoExts.Contains(ext)) return FileCategory.Video;
        return FileCategory.Other;
    }

    public static string GetCategoryFolderName(FileCategory category) => category switch
    {
        FileCategory.Compressed => "Compressed",
        FileCategory.Documents => "Documents",
        FileCategory.Music => "Music",
        FileCategory.Programs => "Programs",
        FileCategory.Video => "Video",
        _ => "Other"
    };

    public static string GetCategoryPersianName(FileCategory category) => category switch
    {
        FileCategory.Compressed => "فایل‌های فشرده",
        FileCategory.Documents => "اسناد",
        FileCategory.Music => "موسیقی",
        FileCategory.Programs => "برنامه‌ها",
        FileCategory.Video => "تصویری",
        _ => "سایر فایل‌ها"
    };

    public static string GetStatusPersianText(DownloadStatus status) => status switch
    {
        DownloadStatus.Queued => "در صف",
        DownloadStatus.Probing => "بررسی سرور...",
        DownloadStatus.Downloading => "در حال دانلود",
        DownloadStatus.Paused => "متوقف",
        DownloadStatus.Assembling => "در حال سرهم‌بندی...",
        DownloadStatus.Verifying => "بررسی سلامت SHA-256...",
        DownloadStatus.Completed => "تکمیل شده",
        DownloadStatus.Failed => "خطا",
        DownloadStatus.IntegrityError => "خطای سلامت فایل",
        DownloadStatus.WaitingForDiskSpace => "کمبود فضای دیسک",
        _ => status.ToString()
    };

    public static string GetConnectionModeLabel(ConnectionMode mode) => mode switch
    {
        ConnectionMode.Auto => "Auto (هوشمند)",
        ConnectionMode.Fixed8 => "8 کانکشن",
        ConnectionMode.Fixed16 => "16 کانکشن",
        ConnectionMode.Fixed24 => "24 کانکشن",
        ConnectionMode.Fixed32 => "32 کانکشن",
        _ => $"{(int)mode} کانکشن"
    };

    public static string GetNetworkModeLabel(NetworkDispatchMode mode) => mode switch
    {
        NetworkDispatchMode.AutoBonding => "تجمیع خودکار شبکه‌ها",
        NetworkDispatchMode.ManualSelection => "انتخاب دستی شبکه‌ها",
        NetworkDispatchMode.SystemDefault => "پیش‌فرض ویندوز",
        _ => mode.ToString()
    };

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "نامشخص";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{value:0} {units[unit]}" : $"{value:0.##} {units[unit]}";
    }

    public static string FormatSpeed(double bytesPerSec)
    {
        if (bytesPerSec <= 0.5) return "0 B/s";
        string[] units = ["B/s", "KB/s", "MB/s", "GB/s"];
        double value = bytesPerSec;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:0.##} {units[unit]}";
    }

    public static string FormatMbps(double bytesPerSec)
    {
        double mbps = bytesPerSec * 8.0 / 1_000_000.0;
        return mbps < 0.01 ? "0 Mbps" : $"{mbps:0.#} Mbps";
    }

    public static string FormatEta(TimeSpan? eta)
    {
        if (eta is null || eta.Value.TotalSeconds <= 0 || eta.Value.TotalDays > 30)
            return "—";
        var t = eta.Value;
        if (t.TotalHours >= 1)
            return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
        return $"{t.Minutes:00}:{t.Seconds:00}";
    }

    public static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return $"download_{DateTime.Now:yyyyMMdd_HHmmss}.bin";

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? $"download_{DateTime.Now:yyyyMMdd_HHmmss}.bin" : cleaned;
    }
}
