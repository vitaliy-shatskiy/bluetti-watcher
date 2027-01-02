namespace BluettiWatcher.Install;

/// <summary>One install, update or uninstall at a time: an unshared handle, which Windows closes with the process.</summary>
internal static class InstallLock
{
    private const int SharingViolation = unchecked((int)0x80070020);   // ERROR_SHARING_VIOLATION

    /// <summary>To be disposed at the end of the run; null when another run holds it. Throws when the file cannot be opened for another reason.</summary>
    public static FileStream? Take(string path)
    {
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException e) when (e.HResult == SharingViolation) { return null; }
    }
}
