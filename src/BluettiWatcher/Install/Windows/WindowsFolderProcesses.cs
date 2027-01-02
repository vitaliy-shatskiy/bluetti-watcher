using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BluettiWatcher.Install.Windows;

/// <summary>
/// <see cref="IFolderProcesses"/> over QueryFullProcessImageName, which needs only the limited query right: unlike
/// <see cref="Process.MainModule"/> it answers for processes of other accounts too and throws for none.
/// </summary>
/// <param name="ownId">The caller's own process, listed but never ended: an install that ended itself would stop half-way.</param>
internal sealed partial class WindowsFolderProcesses(int ownId) : IFolderProcesses
{
    private const uint Terminate = 0x1;
    private const uint QueryLimitedInformation = 0x1000;
    private const int PathSize = 32768;

    public WindowsFolderProcesses() : this(Environment.ProcessId) { }

    public IReadOnlyList<FolderProcess> List(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var found = new List<FolderProcess>();
        char[] buffer = new char[PathSize];
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (ExePath(process.Id, buffer) is { } path && IsUnder(path, folder)) found.Add(new FolderProcess(process.Id, path));
            }
        }
        return found;
    }

    public void Kill(string folder)
    {
        foreach (var process in List(folder))
        {
            if (process.Id != ownId) End(process.Id, folder);
        }
    }

    /// <summary>
    /// Ends the process only when its exe lies in the folder now: the id may belong to another one since it was listed. The
    /// open handle keeps the id from being given away between the check and the end.
    /// </summary>
    internal static void End(int id, string folder)
    {
        using var handle = OpenProcess(Terminate | QueryLimitedInformation, false, id);
        if (handle.IsInvalid || ExePath(handle, new char[PathSize]) is not { } path || !IsUnder(path, folder)) return;
        _ = TerminateProcess(handle, 1);   // refused or gone: the caller lists again
    }

    /// <summary>Whether <paramref name="path"/> lies below the folder itself, not below one whose name only begins the same.</summary>
    internal static bool IsUnder(string path, string folder) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>The path of the exe of a process; null when it is gone or Windows does not tell it.</summary>
    internal static string? ExePath(int id) => ExePath(id, new char[PathSize]);

    private static string? ExePath(int id, char[] buffer)
    {
        using var handle = OpenProcess(QueryLimitedInformation, false, id);
        return handle.IsInvalid ? null : ExePath(handle, buffer);
    }

    private static string? ExePath(SafeProcessHandle handle, char[] buffer)
    {
        int length = buffer.Length;
        return QueryFullProcessImageName(handle, 0, buffer, ref length) ? new string(buffer, 0, length) : null;
    }

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(SafeProcessHandle process, uint exitCode);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, [Out] char[] path, ref int length);
}
