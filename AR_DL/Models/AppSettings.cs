using System.IO;

namespace AR_DL.Models;

public sealed class AppSettings
{
    public string DefaultDownloadDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Downloads",
        "AR_DL");

    public string TempAssemblyDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AR_DL",
        "Temp");

    public bool OrganizeByCategoryFolders { get; set; } = true;

    public ConnectionMode DefaultConnectionMode { get; set; } = ConnectionMode.Auto;
    public int MaxConcurrentDownloads { get; set; } = 3;
    public int GlobalSpeedLimitKBps { get; set; } // 0 = unlimited

    public NetworkDispatchMode DefaultNetworkMode { get; set; } = NetworkDispatchMode.AutoBonding;
    public List<string> PreferredNetworkIds { get; set; } = [];
    public bool AutoFailoverOnNetworkDrop { get; set; } = true;

    public bool VerifyIntegrityAndSha256 { get; set; } = true;
    public bool DeleteTempFilesAfterAssembly { get; set; } = true;
    public bool StrictETagValidation { get; set; } = true;

    public int MaxRetryAttempts { get; set; } = 8;
    public int ConnectionTimeoutSeconds { get; set; } = 20;
    public int BufferSizeKB { get; set; } = 128;

    public string DefaultUserAgent { get; set; } =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 AR_DL/1.1";

    public bool AutoCaptureClipboardUrl { get; set; } = true;
    public bool OverwriteExistingFiles { get; set; } = false;

    public string LanguageCode { get; set; } = string.Empty;
    public bool LanguageSelected { get; set; } = false;

    public void EnsureDirectoriesExist()
    {
        if (!string.IsNullOrWhiteSpace(DefaultDownloadDirectory))
            Directory.CreateDirectory(DefaultDownloadDirectory);
        if (!string.IsNullOrWhiteSpace(TempAssemblyDirectory))
            Directory.CreateDirectory(TempAssemblyDirectory);
    }
}
