using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BluettiWatcher.Install.Windows;

/// <summary>
/// <see cref="IFolderProcesses"/> over QueryFullProcessImageName, which needs only the limited query right: unlike
/// <see cref="Process.MainModule"/> it answers for processes of other accounts too and throws for none.
/// </summary>
internal sealed partial class WindowsFolderProcesses : IFolderProcesses
{
    private const uint QueryLimitedInformation = 0x1000;
    private const int PathSize = 32768;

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

    public void Kill(string folder) => throw new NotSupportedException();

    /// <summary>Whether <paramref name="path"/> lies below the folder itself, not below one whose name only begins the same.</summary>
    internal static bool IsUnder(string path, string folder) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string? ExePath(int id, char[] buffer)
    {
        using var handle = OpenProcess(QueryLimitedInformation, false, id);
        if (handle.IsInvalid) return null;
        int length = buffer.Length;
        return QueryFullProcessImageName(handle, 0, buffer, ref length) ? new string(buffer, 0, length) : null;
    }

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, [Out] char[] path, ref int length);
}
