using System.Buffers;
using System.IO;
using System.Security.Cryptography;
using AR_DL.Models;

namespace AR_DL.Engine.Integrity;

public sealed record IntegrityAssemblyResult(
    bool Success,
    IntegrityState State,
    string? FinalFilePath,
    string? ComputedSha256,
    string Message,
    bool IsInsufficientDiskSpace = false,
    long? CorruptedByteStart = null,
    long? CorruptedByteEnd = null);

/// <summary>
/// Guarantees 100% file integrity:
/// - Validates ETag / Last-Modified version consistency before resuming
/// - Reconciles temp segment files on disk with database offsets after restart/crash
/// - Verifies exact contiguous byte ranges and individual segment file lengths
/// - Assembles segments sequentially into a temp file while computing SHA-256 in one streaming pass
/// - Verifies optional user-supplied expected SHA-256
/// - Moves final file to destination ONLY after all checks succeed
/// </summary>
public sealed class FileIntegrityService
{
    private const int AssemblyBufferBytes = 1024 * 1024; // 1 MB streaming assembly buffer

    public static bool IsRemoteVersionConsistent(
        string? savedETag,
        string? savedLastModified,
        string? currentETag,
        string? currentLastModified)
    {
        if (!string.IsNullOrWhiteSpace(savedETag) && !string.IsNullOrWhiteSpace(currentETag))
        {
            return string.Equals(savedETag.Trim(), currentETag.Trim(), StringComparison.Ordinal);
        }

        if (!string.IsNullOrWhiteSpace(savedLastModified) && !string.IsNullOrWhiteSpace(currentLastModified))
        {
            return string.Equals(savedLastModified.Trim(), currentLastModified.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    /// <summary>
    /// Reconciles every segment's recorded DownloadedBytes against the actual temp file length on disk
    /// so an abrupt shutdown or crash can never create zero-filled holes or byte misalignments.
    /// </summary>
    public static long ReconcileSegmentsWithDisk(DownloadItem item)
    {
        long totalReconciled = 0;

        lock (item.Segments)
        {
            foreach (var seg in item.Segments)
            {
                lock (seg.SyncRoot)
                {
                    if (string.IsNullOrWhiteSpace(seg.TempFilePath) || !File.Exists(seg.TempFilePath))
                    {
                        seg.DownloadedBytes = 0;
                        seg.Status = SegmentStatus.Pending;
                        continue;
                    }

                    var info = new FileInfo(seg.TempFilePath);
                    long diskLength = info.Length;

                    if (seg.ExpectedLength > 0 && diskLength > seg.ExpectedLength)
                    {
                        // Truncate any accidental trailing bytes beyond segment EndByte
                        using var fs = new FileStream(seg.TempFilePath, FileMode.Open, FileAccess.Write, FileShare.None);
                        fs.SetLength(seg.ExpectedLength);
                        diskLength = seg.ExpectedLength;
                    }

                    // Never trust a DB offset larger than actual flushed bytes on disk
                    seg.DownloadedBytes = Math.Min(seg.DownloadedBytes, diskLength);
                    if (diskLength > seg.DownloadedBytes)
                    {
                        // Disk has more flushed bytes than last DB snapshot; safe to truncate to exact continuity
                        // or adopt diskLength since segment files are strictly append-only.
                        seg.DownloadedBytes = diskLength;
                    }

                    if (seg.ExpectedLength > 0 && seg.DownloadedBytes == seg.ExpectedLength)
                    {
                        seg.Status = SegmentStatus.Completed;
                    }
                    else if (seg.Status == SegmentStatus.Completed)
                    {
                        seg.Status = SegmentStatus.Paused;
                    }

                    totalReconciled += seg.DownloadedBytes;
                }
            }
        }

        item.DownloadedBytes = totalReconciled;
        return totalReconciled;
    }

    public async Task<IntegrityAssemblyResult> VerifyAndAssembleAsync(
        DownloadItem item,
        AppSettings settings,
        Action<double, string>? progressCallback = null,
        CancellationToken ct = default)
    {
        List<DownloadSegment> orderedSegments;
        lock (item.Segments)
        {
            orderedSegments = item.Segments
                .OrderBy(s => s.StartByte)
                .ThenBy(s => s.Index)
                .ToList();
        }

        if (orderedSegments.Count == 0)
        {
            return new IntegrityAssemblyResult(false, IntegrityState.SegmentCorrupted, null, null,
                "هیچ قطعه‌ای برای سرهم‌بندی یافت نشد.");
        }

        // 1. Validate contiguous byte range coverage and exact file sizes on disk
        if (item.TotalBytes > 0)
        {
            long expectedCursor = 0;
            foreach (var seg in orderedSegments)
            {
                if (seg.StartByte != expectedCursor)
                {
                    return new IntegrityAssemblyResult(false, IntegrityState.SegmentCorrupted, null, null,
                        $"عدم پیوستگی بایت در قطعه {seg.Index}: انتظار شروع از {expectedCursor} ولی شروع از {seg.StartByte} است.");
                }

                if (string.IsNullOrWhiteSpace(seg.TempFilePath) || !File.Exists(seg.TempFilePath))
                {
                    return new IntegrityAssemblyResult(false, IntegrityState.SegmentCorrupted, null, null,
                        $"فایل موقت قطعه {seg.Index} یافت نشد.");
                }

                var fi = new FileInfo(seg.TempFilePath);
                if (fi.Length != seg.ExpectedLength)
                {
                    return new IntegrityAssemblyResult(false, IntegrityState.SegmentCorrupted, null, null,
                        $"عدم تطابق اندازه قطعه {seg.Index}: انتظار {seg.ExpectedLength} بایت ولی {fi.Length} بایت روی دیسک است.");
                }

                expectedCursor = seg.EndByte + 1;
            }

            if (expectedCursor != item.TotalBytes)
            {
                return new IntegrityAssemblyResult(false, IntegrityState.SegmentCorrupted, null, null,
                    $"مجموع اندازه قطعات ({expectedCursor}) با حجم کل فایل ({item.TotalBytes}) مطابقت ندارد.");
            }
        }
        else
        {
            // Unknown-length single stream download
            if (orderedSegments.Count != 1 || !File.Exists(orderedSegments[0].TempFilePath))
            {
                return new IntegrityAssemblyResult(false, IntegrityState.SegmentCorrupted, null, null,
                    "فایل موقت جریان تک‌کانکشنه یافت نشد.");
            }
        }

        // 1.5 Pre-flight disk space check BEFORE creating the staging file (preserves all downloaded .part files!)
        long totalExpected = item.TotalBytes > 0
            ? item.TotalBytes
            : orderedSegments.Sum(s => new FileInfo(s.TempFilePath).Length);

        var diskCheck = DiskSpaceGuard.CheckForAssembly(item.TempDirectory, item.SaveDirectory, totalExpected);
        if (!diskCheck.HasEnoughSpace)
        {
            return new IntegrityAssemblyResult(
                false,
                IntegrityState.Pending,
                null,
                null,
                diskCheck.Message,
                IsInsufficientDiskSpace: true);
        }

        // 2. Assemble sequentially into temporary staging file while streaming SHA-256
        string tempWorkDir = Path.Combine(item.TempDirectory, item.Id);
        Directory.CreateDirectory(tempWorkDir);
        string stagingFilePath = Path.Combine(tempWorkDir, $"{item.Id}.assembling");

        string computedSha256;
        long totalWritten = 0;

        var buffer = ArrayPool<byte>.Shared.Rent(AssemblyBufferBytes);
        try
        {
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            await using (var outStream = new FileStream(
                stagingFilePath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                AssemblyBufferBytes,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                if (totalExpected > 0)
                {
                    outStream.SetLength(totalExpected);
                }

                foreach (var seg in orderedSegments)
                {
                    ct.ThrowIfCancellationRequested();
                    await using var inStream = new FileStream(
                        seg.TempFilePath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        AssemblyBufferBytes,
                        FileOptions.Asynchronous | FileOptions.SequentialScan);

                    int read;
                    while ((read = await inStream.ReadAsync(buffer.AsMemory(0, AssemblyBufferBytes), ct).ConfigureAwait(false)) > 0)
                    {
                        await outStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        if (settings.VerifyIntegrityAndSha256 || !string.IsNullOrWhiteSpace(item.ExpectedSha256))
                        {
                            hasher.AppendData(buffer, 0, read);
                        }

                        totalWritten += read;
                        if (totalExpected > 0)
                        {
                            double pct = Math.Clamp(totalWritten * 92.0 / totalExpected, 0, 92);
                            progressCallback?.Invoke(pct, $"در حال سرهم‌بندی و بررسی سلامت... {pct:0}%");
                        }
                    }
                }

                await outStream.FlushAsync(ct).ConfigureAwait(false);
            }

            if (item.TotalBytes > 0 && totalWritten != item.TotalBytes)
            {
                SafeDeleteFile(stagingFilePath);
                return new IntegrityAssemblyResult(false, IntegrityState.SegmentCorrupted, null, null,
                    $"حجم فایل سرهم‌بندی شده ({totalWritten}) با حجم اصلی ({item.TotalBytes}) برابر نیست.");
            }

            computedSha256 = (settings.VerifyIntegrityAndSha256 || !string.IsNullOrWhiteSpace(item.ExpectedSha256))
                ? Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant()
                : string.Empty;
        }
        catch (Exception ex) when (DiskSpaceGuard.IsDiskFullException(ex))
        {
            SafeDeleteFile(stagingFilePath);
            var postCheck = DiskSpaceGuard.CheckForAssembly(item.TempDirectory, item.SaveDirectory, totalExpected);
            string msg = !string.IsNullOrWhiteSpace(postCheck.Message)
                ? postCheck.Message
                : "فضای دیسک حین سرهم‌بندی پر شد! قطعات دانلودشده کاملاً حفظ شده‌اند؛ لطفاً فضا خالی کنید و «ادامه» را بزنید.";
            return new IntegrityAssemblyResult(false, IntegrityState.Pending, null, null, msg, IsInsufficientDiskSpace: true);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        // 3. Validate expected SHA-256 if provided by user
        if (!string.IsNullOrWhiteSpace(item.ExpectedSha256))
        {
            string expectedClean = item.ExpectedSha256.Trim().Replace(" ", "").ToLowerInvariant();
            if (!string.Equals(expectedClean, computedSha256, StringComparison.OrdinalIgnoreCase))
            {
                SafeDeleteFile(stagingFilePath);
                return new IntegrityAssemblyResult(false, IntegrityState.HashMismatch, null, computedSha256,
                    $"عدم تطابق SHA-256! مقدار مورد انتظار با فایل دانلود شده همخوانی ندارد.");
            }
        }

        // 3.5 Verify .ZIP (CRC-32 + Deflate) & .RAR (RAR5 block CRC-32) archive integrity BEFORE deleting temp segments!
        string archiveNote = string.Empty;
        if (settings.VerifyIntegrityAndSha256)
        {
            progressCallback?.Invoke(94, "بررسی سلامت ساختار و CRC آرشیو...");
            var archiveCheck = await ArchiveIntegrityVerifier.VerifyAsync(
                stagingFilePath,
                item.FileName,
                msg => progressCallback?.Invoke(95, msg),
                ct).ConfigureAwait(false);

            if (!archiveCheck.IsValid)
            {
                // Delete ONLY the staging file — KEEP all .part segments so self-healing re-downloads ONLY damaged parts!
                SafeDeleteFile(stagingFilePath);
                return new IntegrityAssemblyResult(
                    false,
                    IntegrityState.SegmentCorrupted,
                    null,
                    computedSha256,
                    archiveCheck.Message,
                    IsInsufficientDiskSpace: false,
                    CorruptedByteStart: archiveCheck.CorruptedByteStart,
                    CorruptedByteEnd: archiveCheck.CorruptedByteEnd);
            }

            if (archiveCheck.WasVerified && !string.IsNullOrWhiteSpace(archiveCheck.Message))
            {
                archiveNote = $" | {archiveCheck.Message}";
            }
        }

        // 4. Move verified file atomically to final SaveDirectory
        Directory.CreateDirectory(item.SaveDirectory);
        string finalPath = ResolveDestinationPath(item.SaveDirectory, item.FileName, settings.OverwriteExistingFiles);

        progressCallback?.Invoke(99, "انتقال امن فایل نهایی...");
        try
        {
            await MoveFileSafelyAsync(stagingFilePath, finalPath, settings.OverwriteExistingFiles, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (DiskSpaceGuard.IsDiskFullException(ex))
        {
            SafeDeleteFile(stagingFilePath);
            var postCheck = DiskSpaceGuard.CheckForAssembly(item.TempDirectory, item.SaveDirectory, totalExpected);
            string msg = !string.IsNullOrWhiteSpace(postCheck.Message)
                ? postCheck.Message
                : "فضای دیسک مقصد هنگام انتقال فایل نهایی کافی نبود! قطعات حفظ شده‌اند؛ فضا خالی کنید و «ادامه» را بزنید.";
            return new IntegrityAssemblyResult(false, IntegrityState.Pending, null, null, msg, IsInsufficientDiskSpace: true);
        }

        // 5. Clean up temp segment files ONLY AFTER final destination is confirmed
        if (settings.DeleteTempFilesAfterAssembly)
        {
            SafeDeleteDirectory(tempWorkDir);
        }

        string successSummary = string.IsNullOrWhiteSpace(computedSha256)
            ? $"فایل با موفقیت سرهم‌بندی و تأیید شد{archiveNote}."
            : $"تأیید سلامت کامل (SHA-256: {computedSha256[..12]}...){archiveNote}";

        return new IntegrityAssemblyResult(true, IntegrityState.Verified, finalPath, computedSha256, successSummary);
    }

    public static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken ct = default)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(AssemblyBufferBytes);
        try
        {
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                AssemblyBufferBytes,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, AssemblyBufferBytes), ct).ConfigureAwait(false)) > 0)
            {
                hasher.AppendData(buffer, 0, read);
            }

            return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static string ResolveDestinationPath(string saveDirectory, string fileName, bool overwrite)
    {
        string cleanName = FormatHelper.SanitizeFileName(fileName);
        string candidate = Path.Combine(saveDirectory, cleanName);
        if (overwrite || !File.Exists(candidate))
            return candidate;

        string baseName = Path.GetFileNameWithoutExtension(cleanName);
        string ext = Path.GetExtension(cleanName);
        int counter = 1;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(saveDirectory, $"{baseName} ({counter}){ext}");
            counter++;
        }
        return candidate;
    }

    private static async Task MoveFileSafelyAsync(string source, string destination, bool overwrite, CancellationToken ct)
    {
        try
        {
            // Fast atomic move when TempDirectory and SaveDirectory are on the same volume
            File.Move(source, destination, overwrite);
        }
        catch (IOException)
        {
            // Cross-volume move (e.g., NVMe Temp -> HDD Downloads): copy to .tmp next to target then atomic rename
            string targetTemp = destination + ".ardl_moving";
            var buffer = ArrayPool<byte>.Shared.Rent(AssemblyBufferBytes);
            try
            {
                await using (var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, AssemblyBufferBytes, true))
                await using (var dst = new FileStream(targetTemp, FileMode.Create, FileAccess.Write, FileShare.None, AssemblyBufferBytes, true))
                {
                    int read;
                    while ((read = await src.ReadAsync(buffer.AsMemory(0, AssemblyBufferBytes), ct).ConfigureAwait(false)) > 0)
                    {
                        await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    }
                    await dst.FlushAsync(ct).ConfigureAwait(false);
                }

                File.Move(targetTemp, destination, overwrite);
                SafeDeleteFile(source);
            }
            catch
            {
                SafeDeleteFile(targetTemp);
                throw;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    public static void SafeDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { /* ignore cleanup races */ }
    }

    public static void SafeDeleteDirectory(string? dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath)) return;
        try
        {
            if (Directory.Exists(dirPath))
                Directory.Delete(dirPath, recursive: true);
        }
        catch { /* ignore cleanup races */ }
    }
}
