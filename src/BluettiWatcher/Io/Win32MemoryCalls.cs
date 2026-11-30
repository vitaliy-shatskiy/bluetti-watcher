using System.Runtime.InteropServices;

namespace BluettiWatcher.Io;

/// <summary>The kernel32 calls behind <see cref="IMemoryCalls"/>.</summary>
internal sealed partial class Win32MemoryCalls : IMemoryCalls
{
    private const int HeapOptimizeResourcesClass = 3;   // HEAP_INFORMATION_CLASS.HeapOptimizeResources
    private const uint HeapOptimizeResourcesCurrentVersion = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct HeapOptimizeResourcesInformation
    {
        public uint Version;
        public uint Flags;
    }

    public int HeapCompact()
    {
        // 0 with no error = no free block at all, not a failure.
        return NativeHeapCompact(GetProcessHeap(), 0) != 0 ? 0 : Marshal.GetLastPInvokeError();
    }

    public int HeapOptimizeResources()
    {
        var info = new HeapOptimizeResourcesInformation { Version = HeapOptimizeResourcesCurrentVersion, Flags = 0 };
        // A null heap handle = every heap of the process.
        return HeapSetInformation(0, HeapOptimizeResourcesClass, ref info, (nuint)Marshal.SizeOf<HeapOptimizeResourcesInformation>())
            ? 0 : Marshal.GetLastPInvokeError();
    }

    public int TrimWorkingSet() => SetProcessWorkingSetSizeEx(GetCurrentProcess(), -1, -1, 0) ? 0 : Marshal.GetLastPInvokeError();

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetProcessHeap();

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll", EntryPoint = "HeapCompact", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nuint NativeHeapCompact(nint heap, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool HeapSetInformation(nint heap, int informationClass, ref HeapOptimizeResourcesInformation information, nuint length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessWorkingSetSizeEx(nint process, nint minimum, nint maximum, uint flags);
}
