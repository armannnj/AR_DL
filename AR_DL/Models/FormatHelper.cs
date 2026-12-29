using System.IO;
using AR_DL.Localization;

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
        FileCategory.Compressed => Loc.Get("Str_Sidebar_Compressed"),
        FileCategory.Documents => Loc.Get("Str_Sidebar_Documents"),
        FileCategory.Music => Loc.Get("Str_Sidebar_Music"),
        FileCategory.Programs => Loc.Get("Str_Sidebar_Programs"),
        FileCategory.Video => Loc.Get("Str_Sidebar_Video"),
        _ => Loc.Get("Str_Sidebar_Other")
    };

    public static string GetStatusPersianText(DownloadStatus status) => status switch
    {
        DownloadStatus.Queued => Loc.Get("Str_Status_Queued"),
        DownloadStatus.Probing => Loc.Get("Str_Status_Probing"),
        DownloadStatus.Downloading => Loc.Get("Str_Status_Downloading"),
        DownloadStatus.Paused => Loc.Get("Str_Status_Paused"),
        DownloadStatus.Assembling => Loc.Get("Str_Status_Assembling"),
        DownloadStatus.Verifying => Loc.Get("Str_Status_Verifying"),
        DownloadStatus.Completed => Loc.Get("Str_Status_Completed"),
        DownloadStatus.Failed => Loc.Get("Str_Status_Failed"),
        DownloadStatus.IntegrityError => Loc.Get("Str_Status_IntegrityError"),
        DownloadStatus.WaitingForDiskSpace => Loc.Get("Str_Status_WaitingDisk"),
        _ => status.ToString()
    };

    public static string GetConnectionModeLabel(ConnectionMode mode) => mode switch
    {
        ConnectionMode.Auto => Loc.Get("Str_Conn_Auto"),
        ConnectionMode.Fixed8 => Loc.Format("Str_Conn_FixedFmt", 8),
        ConnectionMode.Fixed16 => Loc.Format("Str_Conn_FixedFmt", 16),
        ConnectionMode.Fixed24 => Loc.Format("Str_Conn_FixedFmt", 24),
        ConnectionMode.Fixed32 => Loc.Format("Str_Conn_FixedFmt", 32),
        _ => Loc.Format("Str_Conn_FixedFmt", (int)mode)
    };

    public static string GetNetworkModeLabel(NetworkDispatchMode mode) => mode switch
    {
        NetworkDispatchMode.AutoBonding => Loc.Get("Str_Net_AutoBonding"),
        NetworkDispatchMode.ManualSelection => Loc.Get("Str_Net_Manual"),
        NetworkDispatchMode.SystemDefault => Loc.Get("Str_Net_SystemDefault"),
        _ => mode.ToString()
    };

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return Loc.Get("Str_Unknown");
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
