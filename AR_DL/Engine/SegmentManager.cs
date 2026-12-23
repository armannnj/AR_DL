using System.IO;
using System.Text.Json;
using AR_DL.Engine.Integrity;
using AR_DL.Models;

namespace AR_DL.Engine;

/// <summary>
/// Manages independent per-segment temporary files, initial partitioning, crash-safe manifest backup,
/// and thread-safe Dynamic Work Stealing (splitting the largest active segment when faster connections
/// or faster network adapters finish early).
/// </summary>
public sealed class SegmentManager
{
    public const long MinSplitRemainingBytes = 2L * 1024 * 1024; // 2 MB minimum remaining to split
    public const long MinSplitHeadroomBytes = 1024L * 1024;      // 1 MB safety headroom (> max 512 KB I/O buffer) so work-stealing can never race active writes

    private static readonly JsonSerializerOptions ManifestJsonOptions = new() { WriteIndented = true };

    public string GetWorkDirectory(DownloadItem item)
    {
        string workDir = Path.Combine(item.TempDirectory, item.Id);
        Directory.CreateDirectory(workDir);
        return workDir;
    }

    public void InitializeSegments(DownloadItem item, int segmentCount)
    {
        string workDir = GetWorkDirectory(item);
        lock (item.Segments)
        {
            item.Segments.Clear();

            if (!item.SupportsRange || item.TotalBytes <= 0 || segmentCount <= 1)
            {
                item.Segments.Add(new DownloadSegment
                {
                    DownloadId = item.Id,
                    Index = 0,
                    StartByte = 0,
                    EndByte = item.TotalBytes > 0 ? item.TotalBytes - 1 : -1,
                    DownloadedBytes = 0,
                    Status = SegmentStatus.Pending,
                    TempFilePath = Path.Combine(workDir, "seg_0000.part")
                });
            }
            else
            {
                int count = Math.Clamp(segmentCount, 1, 32);
                long baseChunkSize = item.TotalBytes / count;
                long cursor = 0;

                for (int i = 0; i < count; i++)
                {
                    long end = (i == count - 1) ? (item.TotalBytes - 1) : (cursor + baseChunkSize - 1);
                    item.Segments.Add(new DownloadSegment
                    {
                        DownloadId = item.Id,
                        Index = i,
                        StartByte = cursor,
                        EndByte = end,
                        DownloadedBytes = 0,
                        Status = SegmentStatus.Pending,
                        TempFilePath = Path.Combine(workDir, $"seg_{i:0000}.part")
                    });
                    cursor = end + 1;
                }
            }
        }

        SaveManifestSafe(item);
    }

    public void ResetTempWorkspace(DownloadItem item)
    {
        string workDir = Path.Combine(item.TempDirectory, item.Id);
        FileIntegrityService.SafeDeleteDirectory(workDir);
        lock (item.Segments)
        {
            item.Segments.Clear();
        }
        item.DownloadedBytes = 0;
    }

    /// <summary>
    /// Resets ONLY a single corrupted segment so it can be cleanly re-downloaded from its StartByte
    /// without losing any other healthy segments.
    /// </summary>
    public void ResetSingleSegment(DownloadItem item, DownloadSegment segment)
    {
        lock (segment.SyncRoot)
        {
            FileIntegrityService.SafeDeleteFile(segment.TempFilePath);
            segment.DownloadedBytes = 0;
            segment.Status = SegmentStatus.Pending;
            segment.RetryCount = 0;
            segment.CurrentSpeedBytesPerSec = 0;
            segment.LastError = null;
        }
        item.DownloadedBytes = ComputeTotalDownloadedBytes(item);
        SaveManifestSafe(item);
    }

    /// <summary>
    /// Finds and resets ONLY the segment(s) overlapping a detected corrupted byte range [corruptStart..corruptEnd],
    /// returning the list of segment indices scheduled for targeted re-download.
    /// </summary>
    public List<int> ResetSegmentsForByteRange(DownloadItem item, long? corruptStart, long? corruptEnd)
    {
        var resetIndices = new List<int>();
        lock (item.Segments)
        {
            bool hasSpecificRange = corruptStart.HasValue && corruptEnd.HasValue && corruptEnd.Value >= corruptStart.Value;
            foreach (var seg in item.Segments)
            {
                bool overlaps = !hasSpecificRange ||
                                (seg.StartByte <= corruptEnd!.Value && seg.EndByte >= corruptStart!.Value);
                if (!overlaps)
                    continue;

                lock (seg.SyncRoot)
                {
                    FileIntegrityService.SafeDeleteFile(seg.TempFilePath);
                    seg.DownloadedBytes = 0;
                    seg.Status = SegmentStatus.Pending;
                    seg.RetryCount = 0;
                    seg.CurrentSpeedBytesPerSec = 0;
                    seg.LastError = null;
                    resetIndices.Add(seg.Index);
                }
            }
        }

        item.DownloadedBytes = ComputeTotalDownloadedBytes(item);
        SaveManifestSafe(item);
        return resetIndices;
    }

    /// <summary>
    /// Atomically claims the next unfinished segment (Pending/Paused/Failed).
    /// </summary>
    public DownloadSegment? TryClaimPendingSegment(DownloadItem item)
    {
        lock (item.Segments)
        {
            foreach (var seg in item.Segments)
            {
                lock (seg.SyncRoot)
                {
                    if (seg.Status is SegmentStatus.Pending or SegmentStatus.Paused or SegmentStatus.Failed)
                    {
                        if (seg.ExpectedLength > 0 && seg.DownloadedBytes >= seg.ExpectedLength)
                        {
                            seg.Status = SegmentStatus.Completed;
                            continue;
                        }

                        seg.Status = SegmentStatus.Connecting;
                        return seg;
                    }
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Thread-safe Dynamic Work Stealing: finds the segment with the largest remaining byte span
    /// and splits its remaining range cleanly in half, creating a brand-new independent temp segment file.
    /// </summary>
    public DownloadSegment? TrySplitLargestSegment(DownloadItem item)
    {
        if (!item.SupportsRange || item.TotalBytes <= 0)
            return null;

        string workDir = GetWorkDirectory(item);

        lock (item.Segments)
        {
            if (item.Segments.Count >= 64) // Safety cap on total segment fragments per file
                return null;

            DownloadSegment? best = null;
            long bestRemaining = 0;

            foreach (var seg in item.Segments)
            {
                lock (seg.SyncRoot)
                {
                    if (seg.Status is SegmentStatus.Completed)
                        continue;

                    long remaining = seg.RemainingBytes;
                    if (remaining >= MinSplitRemainingBytes && remaining > bestRemaining)
                    {
                        best = seg;
                        bestRemaining = remaining;
                    }
                }
            }

            if (best is null)
                return null;

            lock (best.SyncRoot)
            {
                long currentPos = best.StartByte + best.DownloadedBytes;
                long remaining = best.EndByte - currentPos + 1;
                if (remaining < MinSplitRemainingBytes)
                    return null;

                long half = remaining / 2;
                if (half < MinSplitHeadroomBytes)
                    return null;

                long splitStart = currentPos + half;
                long originalEnd = best.EndByte;
                if (splitStart <= currentPos || splitStart > originalEnd)
                    return null;

                // Shrink active segment's EndByte atomically
                best.EndByte = splitStart - 1;

                int nextIndex = item.Segments.Count > 0 ? item.Segments.Max(s => s.Index) + 1 : 0;
                var stolen = new DownloadSegment
                {
                    DownloadId = item.Id,
                    Index = nextIndex,
                    StartByte = splitStart,
                    EndByte = originalEnd,
                    DownloadedBytes = 0,
                    Status = SegmentStatus.Connecting,
                    TempFilePath = Path.Combine(workDir, $"seg_{nextIndex:0000}.part")
                };

                item.Segments.Add(stolen);
                return stolen;
            }
        }
    }

    public bool AreAllSegmentsCompleted(DownloadItem item)
    {
        lock (item.Segments)
        {
            if (item.Segments.Count == 0)
                return false;

            foreach (var seg in item.Segments)
            {
                lock (seg.SyncRoot)
                {
                    if (seg.Status != SegmentStatus.Completed)
                        return false;
                    if (item.TotalBytes > 0 && seg.DownloadedBytes != seg.ExpectedLength)
                        return false;
                }
            }
            return true;
        }
    }

    public long ComputeTotalDownloadedBytes(DownloadItem item)
    {
        long sum = 0;
        lock (item.Segments)
        {
            foreach (var seg in item.Segments)
            {
                lock (seg.SyncRoot)
                {
                    sum += seg.DownloadedBytes;
                }
            }
        }
        return sum;
    }

    public void SaveManifestSafe(DownloadItem item)
    {
        try
        {
            string workDir = GetWorkDirectory(item);
            string manifestPath = Path.Combine(workDir, "manifest.json");
            List<DownloadSegment> copy;
            lock (item.Segments)
            {
                copy = item.Segments.Select(s =>
                {
                    lock (s.SyncRoot)
                    {
                        return new DownloadSegment
                        {
                            Id = s.Id,
                            DownloadId = s.DownloadId,
                            Index = s.Index,
                            StartByte = s.StartByte,
                            EndByte = s.EndByte,
                            DownloadedBytes = s.DownloadedBytes,
                            Status = s.Status,
                            TempFilePath = s.TempFilePath,
                            AssignedNetworkId = s.AssignedNetworkId,
                            AssignedNetworkName = s.AssignedNetworkName,
                            AssignedLocalIp = s.AssignedLocalIp
                        };
                    }
                }).ToList();
            }

            var payload = new
            {
                item.Id,
                item.Url,
                item.FileName,
                item.TotalBytes,
                item.ETag,
                item.LastModified,
                item.SupportsRange,
                Segments = copy
            };

            File.WriteAllText(manifestPath, JsonSerializer.Serialize(payload, ManifestJsonOptions));
        }
        catch
        {
            // Manifest is a secondary backup next to SQLite WAL
        }
    }
}
