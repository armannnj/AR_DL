namespace AR_DL.Models;

public enum DownloadStatus
{
    Queued = 0,
    Probing = 1,
    Downloading = 2,
    Paused = 3,
    Assembling = 4,
    Verifying = 5,
    Completed = 6,
    Failed = 7,
    IntegrityError = 8,
    WaitingForDiskSpace = 9
}

public enum SegmentStatus
{
    Pending = 0,
    Connecting = 1,
    Downloading = 2,
    Paused = 3,
    Completed = 4,
    Failed = 5
}

public enum ConnectionMode
{
    Auto = 0,
    Fixed8 = 8,
    Fixed16 = 16,
    Fixed24 = 24,
    Fixed32 = 32
}

public enum NetworkDispatchMode
{
    /// <summary>
    /// Automatically detects all active internet-capable adapters (e.g. Ethernet + Wi-Fi)
    /// and distributes HTTP Range segments across them weighted by live throughput.
    /// </summary>
    AutoBonding = 0,

    /// <summary>
    /// Uses only the user-selected network adapter(s) for segment dispatch.
    /// </summary>
    ManualSelection = 1,

    /// <summary>
    /// Uses the default Windows routing table without explicit local IP binding.
    /// </summary>
    SystemDefault = 2
}

public enum FileCategory
{
    Compressed = 0,
    Documents = 1,
    Music = 2,
    Programs = 3,
    Video = 4,
    Other = 5
}

public enum IntegrityState
{
    Pending = 0,
    Verified = 1,
    HashMismatch = 2,
    VersionChanged = 3,
    SegmentCorrupted = 4
}

public enum SidebarFilterType
{
    All = 0,
    Category = 1,
    Unfinished = 2,
    Completed = 3,
    Queue = 4
}
