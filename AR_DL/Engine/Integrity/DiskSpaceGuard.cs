using System.IO;
using AR_DL.Models;

namespace AR_DL.Engine.Integrity;

public sealed record DiskSpaceCheckResult(
    bool HasEnoughSpace,
    string DriveName,
    long RequiredBytes,
    long AvailableBytes,
    string Message);

/// <summary>
/// Checks available NTFS/FAT disk space before starting downloads and before assembling segments,
/// preventing silent out-of-space stalls or wasted multi-gigabyte downloads.
/// </summary>
public static class DiskSpaceGuard
{
    public const long SafetyMarginBytes = 64L * 1024 * 1024; // 64 MB breathing room

    // Win32 HRESULTs for disk full
    private const int HResultDiskFull = unchecked((int)0x80070070);       // ERROR_DISK_FULL
    private const int HResultHandleDiskFull = unchecked((int)0x80070027); // ERROR_HANDLE_DISK_FULL

    public static bool IsDiskFullException(Exception? ex)
    {
        while (ex is not null)
        {
            if (ex is IOException ioEx &&
                (ioEx.HResult == HResultDiskFull || ioEx.HResult == HResultHandleDiskFull ||
                 ioEx.Message.Contains("not enough space", StringComparison.OrdinalIgnoreCase) ||
                 ioEx.Message.Contains("disk is full", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
            ex = ex.InnerException;
        }
        return false;
    }

    public static DiskSpaceCheckResult CheckForDownload(string tempDirectory, long remainingBytesToDownload)
    {
        if (remainingBytesToDownload <= 0)
            return new DiskSpaceCheckResult(true, string.Empty, 0, 0, string.Empty);

        long needed = remainingBytesToDownload + SafetyMarginBytes;
        return CheckDrive(tempDirectory, needed, "دانلود فایل");
    }

    public static DiskSpaceCheckResult CheckForAssembly(string tempDirectory, string saveDirectory, long totalFileBytes)
    {
        if (totalFileBytes <= 0)
            return new DiskSpaceCheckResult(true, string.Empty, 0, 0, string.Empty);

        long needed = totalFileBytes + SafetyMarginBytes;

        // 1. Temp drive needs space for the verified staging file (.assembling) before segments are deleted
        var tempCheck = CheckDrive(tempDirectory, needed, "سرهم‌بندی فایل");
        if (!tempCheck.HasEnoughSpace)
            return tempCheck;

        // 2. If SaveDirectory is on a DIFFERENT drive than TempDirectory, Save drive also needs TotalBytes
        string? tempRoot = GetNormalizedRoot(tempDirectory);
        string? saveRoot = GetNormalizedRoot(saveDirectory);

        if (!string.IsNullOrWhiteSpace(saveRoot) &&
            !string.Equals(tempRoot, saveRoot, StringComparison.OrdinalIgnoreCase))
        {
            var saveCheck = CheckDrive(saveDirectory, needed, "ذخیره فایل نهایی");
            if (!saveCheck.HasEnoughSpace)
                return saveCheck;
        }

        return new DiskSpaceCheckResult(true, tempRoot ?? string.Empty, needed, tempCheck.AvailableBytes, string.Empty);
    }

    private static DiskSpaceCheckResult CheckDrive(string directoryPath, long requiredBytes, string phaseLabel)
    {
        try
        {
            string? root = GetNormalizedRoot(directoryPath);
            if (string.IsNullOrWhiteSpace(root))
                return new DiskSpaceCheckResult(true, string.Empty, requiredBytes, 0, string.Empty);

            var drive = new DriveInfo(root);
            if (!drive.IsReady)
                return new DiskSpaceCheckResult(true, root, requiredBytes, 0, string.Empty);

            long available = drive.AvailableFreeSpace;
            if (available < requiredBytes)
            {
                long deficit = requiredBytes - available;
                string msg =
                    $"فضای کافی روی درایو {drive.Name} برای {phaseLabel} وجود ندارد!\n" +
                    $"فضای مورد نیاز: {FormatHelper.FormatBytes(requiredBytes)} | فضای خالی فعلی: {FormatHelper.FormatBytes(available)} (حداقل {FormatHelper.FormatBytes(deficit)} فضا خالی کنید).\n" +
                    $"قطعات دانلودشده کاملاً حفظ شده‌اند — پس از خالی کردن فضا روی دکمه «ادامه» کلیک کنید.";

                return new DiskSpaceCheckResult(false, drive.Name, requiredBytes, available, msg);
            }

            return new DiskSpaceCheckResult(true, drive.Name, requiredBytes, available, string.Empty);
        }
        catch
        {
            // Don't block downloads on UNC network shares where DriveInfo isn't applicable
            return new DiskSpaceCheckResult(true, string.Empty, requiredBytes, 0, string.Empty);
        }
    }

    private static string? GetNormalizedRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            string full = Path.GetFullPath(path);
            string? root = Path.GetPathRoot(full);
            if (string.IsNullOrWhiteSpace(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
                return null;
            return root;
        }
        catch
        {
            return null;
        }
    }
}
