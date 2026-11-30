namespace BluettiWatcher.Io;

/// <summary>The Windows memory calls made after each poll; each returns 0 when done, else the Win32 error code.</summary>
internal interface IMemoryCalls
{
    /// <summary>HeapCompact on the process heap: its free blocks are coalesced and decommitted (private bytes go down).</summary>
    int HeapCompact();

    /// <summary>HeapSetInformation(HeapOptimizeResources) on every heap: the low-fragmentation heaps' caches are freed.</summary>
    int HeapOptimizeResources();

    /// <summary>SetProcessWorkingSetSizeEx(-1, -1): every page leaves the working set; commit is unchanged.</summary>
    int TrimWorkingSet();
}
