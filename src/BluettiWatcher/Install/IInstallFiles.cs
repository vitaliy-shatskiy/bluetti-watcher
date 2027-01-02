namespace BluettiWatcher.Install;

/// <summary>
/// The changes an installation makes on the disk. Each throws <see cref="IOException"/> or
/// <see cref="UnauthorizedAccessException"/>; the tests cut, refuse or record any of them.
/// </summary>
internal interface IInstallFiles
{
    /// <summary>One rename, on one volume.</summary>
    void MoveFolder(string from, string to);

    /// <summary>The folder with all it holds; a link, there or inside, is removed and never followed. None there is no error.</summary>
    void DeleteFolder(string path);

    void DeleteFile(string path);

    void CopyFolder(string from, string to);

    /// <summary>The target is replaced whole or not at all, and is on the disk when this returns.</summary>
    void CopyFile(string from, string to);

    /// <summary>As <see cref="CopyFile"/>.</summary>
    void WriteFile(string path, byte[] content);

    /// <summary>Writes every file of the folder through to the disk; returns those that could not be, each with the reason.</summary>
    IReadOnlyList<string> Flush(string folder);
}
