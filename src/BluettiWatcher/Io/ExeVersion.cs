using System.Diagnostics;

namespace BluettiWatcher.Io;

internal static class ExeVersion
{
    /// <summary>The file version as a release names it; null when there is no such file or it carries none.</summary>
    public static Version? Of(string exe)
    {
        if (!File.Exists(exe)) return null;
        var v = FileVersionInfo.GetVersionInfo(exe);
        return v.FileMajorPart + v.FileMinorPart + v.FileBuildPart == 0 ? null : new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart);
    }
}
