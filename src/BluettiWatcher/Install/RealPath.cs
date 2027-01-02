using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BluettiWatcher.Install;

/// <summary>
/// A path as Windows names the processes that run from it: junctions, short names and subst drives resolved. The data
/// folder can be a junction to another drive; a process started through it runs from the folder behind it.
/// </summary>
internal static partial class RealPath
{
    private const uint ShareAll = 7, OpenExisting = 3, BackupSemantics = 0x02000000;   // the last one opens folders
    private const int PathSize = 32768;
    private const string LocalPrefix = @"\\?\", SharePrefix = @"\\?\UNC\";

    /// <summary>The path itself, made absolute, when it is not there or Windows does not tell.</summary>
    public static string Of(string path)
    {
        using var handle = CreateFile(path, 0, ShareAll, 0, OpenExisting, BackupSemantics, 0);
        char[] buffer = new char[PathSize];
        uint length = handle.IsInvalid ? 0 : GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length) return Path.GetFullPath(path);
        string real = new(buffer, 0, (int)length);
        if (real.StartsWith(SharePrefix, StringComparison.Ordinal)) return @"\\" + real[SharePrefix.Length..];
        return real.StartsWith(LocalPrefix, StringComparison.Ordinal) ? real[LocalPrefix.Length..] : real;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] path, uint size, uint flags);
}
