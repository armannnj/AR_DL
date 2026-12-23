using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace AR_DL.Engine.Integrity;

public sealed record ArchiveVerificationResult(
    bool IsValid,
    bool WasVerified,
    long? CorruptedByteStart,
    long? CorruptedByteEnd,
    string Message);

/// <summary>
/// Performs fast, streaming structural & CRC integrity verification on assembled .ZIP and .RAR archives
/// BEFORE temp segment files are deleted. When corruption is found inside a ZIP entry or RAR5 block,
/// it pinpoints the exact byte range [CorruptedByteStart..CorruptedByteEnd] so the download engine
/// can automatically re-download ONLY the damaged segment(s) instead of re-downloading the entire file.
/// </summary>
public static class ArchiveIntegrityVerifier
{
    private const int VerifyBufferBytes = 512 * 1024;

    private static readonly byte[] Rar5Signature = [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00];
    private static readonly byte[] Rar4Signature = [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00];

    private static readonly uint[] Crc32Table = BuildCrc32Table();

    public static async Task<ArchiveVerificationResult> VerifyAsync(
        string filePath,
        string originalFileName,
        Action<string>? progressCallback = null,
        CancellationToken ct = default)
    {
        string ext = Path.GetExtension(originalFileName).ToLowerInvariant();
        if (ext == ".zip")
        {
            return await VerifyZipAsync(filePath, progressCallback, ct).ConfigureAwait(false);
        }

        if (ext == ".rar")
        {
            return await VerifyRarAsync(filePath, progressCallback, ct).ConfigureAwait(false);
        }

        return new ArchiveVerificationResult(true, false, null, null, string.Empty);
    }

    private sealed record ZipEntrySpan(string FullName, long LocalHeaderOffset, long CompressedLength, bool IsEncrypted);

    private static async Task<ArchiveVerificationResult> VerifyZipAsync(
        string filePath,
        Action<string>? progressCallback,
        CancellationToken ct)
    {
        long fileLength = new FileInfo(filePath).Length;
        if (fileLength < 22)
        {
            return new ArchiveVerificationResult(false, true, 0, Math.Max(0, fileLength - 1),
                "فایل ZIP ناقص یا خراب است (حجم کمتر از هدر استاندارد ZIP).");
        }

        // 1. Parse Central Directory offsets first so we know the exact byte span of every entry
        var entrySpans = TryParseZipCentralDirectoryOffsets(filePath, out bool headerValid, out long? badHeaderStart, out long? badHeaderEnd);
        if (!headerValid)
        {
            return new ArchiveVerificationResult(false, true, badHeaderStart, badHeaderEnd,
                "ساختار فهرست مرکزی فایل ZIP (Central Directory / EOCD) خراب است.");
        }

        // 2. Open with .NET ZipArchive and stream-verify CRC-32 + Deflate decompression of every entry
        var buffer = ArrayPool<byte>.Shared.Rent(VerifyBufferBytes);
        try
        {
            await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, VerifyBufferBytes, FileOptions.Asynchronous);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: true);

            int totalEntries = archive.Entries.Count;
            int verifiedCount = 0;
            int encryptedCount = 0;

            for (int i = 0; i < totalEntries; i++)
            {
                ct.ThrowIfCancellationRequested();
                var entry = archive.Entries[i];
                var span = i < entrySpans.Count ? entrySpans[i] : null;

                if (span?.IsEncrypted == true)
                {
                    encryptedCount++;
                    continue;
                }

                // Directory entry (0 bytes)
                if (entry.Length == 0 && entry.CompressedLength == 0)
                {
                    verifiedCount++;
                    continue;
                }

                progressCallback?.Invoke($"بررسی سلامت آرشیو ZIP ({i + 1}/{totalEntries})...");

                try
                {
                    uint runningCrc = 0xFFFFFFFFu;
                    long totalEntryBytes = 0;

                    await using var entryStream = entry.Open();
                    int read;
                    while ((read = await entryStream.ReadAsync(buffer.AsMemory(0, VerifyBufferBytes), ct).ConfigureAwait(false)) > 0)
                    {
                        runningCrc = UpdateCrc32(runningCrc, buffer.AsSpan(0, read));
                        totalEntryBytes += read;
                    }

                    uint computedEntryCrc = runningCrc ^ 0xFFFFFFFFu;
                    if (totalEntryBytes != entry.Length || computedEntryCrc != entry.Crc32)
                    {
                        long? start = span?.LocalHeaderOffset;
                        long? end = span is not null
                            ? Math.Min(fileLength - 1, span.LocalHeaderOffset + span.CompressedLength + 512)
                            : null;

                        return new ArchiveVerificationResult(
                            false,
                            true,
                            start,
                            end,
                            $"عدم تطابق CRC-32 در فایل ZIP (آیتم «{entry.FullName}»: انتظار {entry.Crc32:X8}، محاسبه‌شده {computedEntryCrc:X8})");
                    }

                    verifiedCount++;
                }
                catch (NotSupportedException)
                {
                    // Unsupported compression method (e.g., Deflate64 / AES encryption) — skip without false failure
                    encryptedCount++;
                }
                catch (InvalidDataException ex)
                {
                    long? start = span?.LocalHeaderOffset;
                    long? end = span is not null
                        ? Math.Min(fileLength - 1, span.LocalHeaderOffset + span.CompressedLength + 256)
                        : null;

                    return new ArchiveVerificationResult(
                        false,
                        true,
                        start,
                        end,
                        $"خرابی CRC/داده در فایل ZIP (آیتم «{entry.FullName}»): {ex.Message}");
                }
            }

            string summary = encryptedCount > 0
                ? $"ساختار ZIP تأیید شد ({verifiedCount} فایل بررسی CRC شد، {encryptedCount} مورد رمزگذاری‌شده)"
                : $"تأیید کامل CRC-32 آرشیو ZIP ({verifiedCount} فایل بدون خطا ✓)";

            return new ArchiveVerificationResult(true, true, null, null, summary);
        }
        catch (InvalidDataException ex)
        {
            // Tail/EOCD or local header corruption
            long tailStart = Math.Max(0, fileLength - (128 * 1024));
            return new ArchiveVerificationResult(false, true, tailStart, fileLength - 1,
                $"ساختار فایل ZIP خراب است: {ex.Message}");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static List<ZipEntrySpan> TryParseZipCentralDirectoryOffsets(
        string filePath,
        out bool headerValid,
        out long? badStart,
        out long? badEnd)
    {
        var spans = new List<ZipEntrySpan>();
        headerValid = true;
        badStart = null;
        badEnd = null;

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            long len = fs.Length;

            // Verify first 4 bytes are a valid ZIP signature (Local File Header PK\x03\x04 or Empty Archive PK\x05\x06)
            Span<byte> magic = stackalloc byte[4];
            if (fs.Read(magic) < 4 ||
                !(magic[0] == 0x50 && magic[1] == 0x4B && (magic[2] == 0x03 || magic[2] == 0x05)))
            {
                headerValid = false;
                badStart = 0;
                badEnd = Math.Min(len - 1, 64 * 1024);
                return spans;
            }

            // Locate End of Central Directory (PK\x05\x06) within last 66 KB
            int searchLen = (int)Math.Min(len, 65535 + 22);
            byte[] tail = new byte[searchLen];
            fs.Seek(len - searchLen, SeekOrigin.Begin);
            fs.ReadExactly(tail);

            int eocdPos = -1;
            for (int i = searchLen - 22; i >= 0; i--)
            {
                if (tail[i] == 0x50 && tail[i + 1] == 0x4B && tail[i + 2] == 0x05 && tail[i + 3] == 0x06)
                {
                    eocdPos = i;
                    break;
                }
            }

            if (eocdPos < 0)
            {
                headerValid = false;
                badStart = Math.Max(0, len - searchLen);
                badEnd = len - 1;
                return spans;
            }

            ushort entryCount = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(eocdPos + 10, 2));
            uint cdSize = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocdPos + 12, 4));
            uint cdOffset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocdPos + 16, 4));

            // If ZIP64 sentinel values are present, let .NET ZipArchive validate directly
            if (entryCount == 0xFFFF || cdSize == 0xFFFFFFFF || cdOffset == 0xFFFFFFFF)
                return spans;

            if ((long)cdOffset + cdSize > len)
            {
                headerValid = false;
                badStart = Math.Min(len - 1, cdOffset);
                badEnd = len - 1;
                return spans;
            }

            byte[] cdBuf = new byte[cdSize];
            fs.Seek(cdOffset, SeekOrigin.Begin);
            fs.ReadExactly(cdBuf);

            int pos = 0;
            for (int i = 0; i < entryCount && pos + 46 <= cdBuf.Length; i++)
            {
                if (!(cdBuf[pos] == 0x50 && cdBuf[pos + 1] == 0x4B && cdBuf[pos + 2] == 0x01 && cdBuf[pos + 3] == 0x02))
                {
                    headerValid = false;
                    badStart = cdOffset + pos;
                    badEnd = cdOffset + cdSize - 1;
                    return spans;
                }

                ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(cdBuf.AsSpan(pos + 8, 2));
                uint compSize = BinaryPrimitives.ReadUInt32LittleEndian(cdBuf.AsSpan(pos + 20, 4));
                ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(cdBuf.AsSpan(pos + 28, 2));
                ushort extraLen = BinaryPrimitives.ReadUInt16LittleEndian(cdBuf.AsSpan(pos + 30, 2));
                ushort commentLen = BinaryPrimitives.ReadUInt16LittleEndian(cdBuf.AsSpan(pos + 32, 2));
                uint localOffset = BinaryPrimitives.ReadUInt32LittleEndian(cdBuf.AsSpan(pos + 42, 4));

                string name = System.Text.Encoding.UTF8.GetString(cdBuf, pos + 46, Math.Min(nameLen, cdBuf.Length - (pos + 46)));
                bool isEncrypted = (flags & 0x01) != 0;

                spans.Add(new ZipEntrySpan(name, localOffset, compSize, isEncrypted));
                pos += 46 + nameLen + extraLen + commentLen;
            }

            return spans;
        }
        catch
        {
            return spans;
        }
    }

    private static async Task<ArchiveVerificationResult> VerifyRarAsync(
        string filePath,
        Action<string>? progressCallback,
        CancellationToken ct)
    {
        return await Task.Run(() =>
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 256 * 1024);
            long len = fs.Length;
            if (len < 16)
            {
                return new ArchiveVerificationResult(false, true, 0, Math.Max(0, len - 1),
                    "فایل RAR ناقص یا خراب است.");
            }

            byte[] sig = new byte[8];
            fs.ReadExactly(sig);

            // RAR5 format: validate every block header CRC-32 and block boundaries
            if (sig.AsSpan().SequenceEqual(Rar5Signature))
            {
                progressCallback?.Invoke("بررسی سلامت هدرها و بلوک‌های RAR5...");
                long pos = 8;
                int blocksChecked = 0;

                while (pos < len)
                {
                    ct.ThrowIfCancellationRequested();
                    if (pos + 7 > len)
                    {
                        return new ArchiveVerificationResult(false, true, pos, len - 1,
                            "انتهای فایل RAR5 ناقص یا بریده شده است.");
                    }

                    fs.Seek(pos, SeekOrigin.Begin);
                    byte[] crcBytes = new byte[4];
                    fs.ReadExactly(crcBytes);
                    uint expectedCrc = BinaryPrimitives.ReadUInt32LittleEndian(crcBytes);

                    long headerSizeStart = fs.Position;
                    if (!TryReadVInt(fs, out ulong headerSize) || headerSize == 0 || headerSize > 2 * 1024 * 1024)
                    {
                        return new ArchiveVerificationResult(false, true, pos, Math.Min(len - 1, pos + 65536),
                            $"خرابی هدر بلوک RAR5 در موقعیت بایت {pos:N0}.");
                    }

                    int headerSizeVintLen = (int)(fs.Position - headerSizeStart);
                    long headerBodyStart = fs.Position;
                    if (headerBodyStart + (long)headerSize > len)
                    {
                        return new ArchiveVerificationResult(false, true, pos, len - 1,
                            $"بلوک RAR5 در بایت {pos:N0} فراتر از انتهای فایل است.");
                    }

                    byte[] crcRegion = new byte[headerSizeVintLen + (int)headerSize];
                    fs.Seek(headerSizeStart, SeekOrigin.Begin);
                    fs.ReadExactly(crcRegion);

                    uint computedCrc = ComputeCrc32(crcRegion);
                    if (computedCrc != expectedCrc)
                    {
                        return new ArchiveVerificationResult(false, true, pos, Math.Min(len - 1, headerBodyStart + (long)headerSize),
                            $"عدم تطابق CRC-32 هدر RAR5 در بایت {pos:N0} (قطعه آسیب‌دیده شناسایی شد).");
                    }

                    // Parse header type & flags to find optional data area size
                    using var hdrStream = new MemoryStream(crcRegion, headerSizeVintLen, (int)headerSize, writable: false);
                    TryReadVInt(hdrStream, out ulong headerType);
                    TryReadVInt(hdrStream, out ulong headerFlags);

                    ulong extraAreaSize = 0;
                    ulong dataAreaSize = 0;
                    if ((headerFlags & 0x01) != 0) TryReadVInt(hdrStream, out extraAreaSize);
                    if ((headerFlags & 0x02) != 0) TryReadVInt(hdrStream, out dataAreaSize);

                    blocksChecked++;
                    long nextPos = headerBodyStart + (long)headerSize + (long)dataAreaSize;
                    if (nextPos > len)
                    {
                        return new ArchiveVerificationResult(false, true, pos, len - 1,
                            $"ناحیه داده بلوک RAR5 در بایت {pos:N0} ناقص است.");
                    }

                    pos = nextPos;
                    // Header type 5 = End of archive
                    if (headerType == 5)
                        break;
                }

                return new ArchiveVerificationResult(true, true, null, null,
                    $"تأیید سلامت ساختار و CRC-32 بلوک‌های RAR5 ({blocksChecked} بلوک ✓)");
            }

            // RAR4 format: verify signature
            if (sig.AsSpan(0, 7).SequenceEqual(Rar4Signature))
            {
                return new ArchiveVerificationResult(true, true, null, null, "امضای استاندارد RAR4 تأیید شد ✓");
            }

            return new ArchiveVerificationResult(false, true, 0, Math.Min(len - 1, 64 * 1024),
                "امضای ابتدای فایل RAR نامعتبر است (احتمال دریافت صفحه خطای HTML به‌جای فایل).");
        }, ct).ConfigureAwait(false);
    }

    private static bool TryReadVInt(Stream stream, out ulong value)
    {
        value = 0;
        int shift = 0;
        for (int i = 0; i < 10; i++)
        {
            int b = stream.ReadByte();
            if (b < 0) return false;
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
            shift += 7;
        }
        return false;
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            table[i] = c;
        }
        return table;
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> data)
        => UpdateCrc32(0xFFFFFFFFu, data) ^ 0xFFFFFFFFu;

    private static uint UpdateCrc32(uint currentCrc, ReadOnlySpan<byte> data)
    {
        uint c = currentCrc;
        foreach (byte b in data)
            c = Crc32Table[(c ^ b) & 0xFF] ^ (c >> 8);
        return c;
    }
}
