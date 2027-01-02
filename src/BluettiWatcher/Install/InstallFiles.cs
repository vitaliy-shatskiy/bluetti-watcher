namespace BluettiWatcher.Install;

/// <summary><see cref="IInstallFiles"/> on the real disk.</summary>
internal sealed class InstallFiles : IInstallFiles
{
    // Links are left out: what they point at is not ours.
    private static readonly EnumerationOptions Inside = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };

    public void MoveFolder(string from, string to) => Directory.Move(from, to);

    public void DeleteFolder(string path)
    {
        var folder = new DirectoryInfo(path);
        if (!folder.Exists) return;
        if (!folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            // Windows deletes no read-only file.
            foreach (var file in folder.EnumerateFiles("*", Inside).Where(f => f.IsReadOnly)) file.IsReadOnly = false;
        }
        folder.Delete(recursive: true);
    }

    public void DeleteFile(string path) => File.Delete(path);

    public void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string folder in Directory.EnumerateDirectories(from, "*", Inside)) Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, folder)));
        foreach (string file in Directory.EnumerateFiles(from, "*", Inside))
        {
            string copy = Path.Combine(to, Path.GetRelativePath(from, file));
            File.Copy(file, copy);
            File.SetAttributes(copy, FileAttributes.Normal);   // a read-only one could be neither flushed nor replaced
        }
    }

    public void CopyFile(string from, string to) => WriteFile(to, File.ReadAllBytes(from));

    public void WriteFile(string path, byte[] content)
    {
        string part = path + ".new";
        try
        {
            File.WriteAllBytes(part, content);
            ToDisk(part);
            File.Move(part, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            File.Delete(part);   // a full disk needs the room back
            throw;
        }
        ToDisk(path);   // the rename too
    }

    public IReadOnlyList<string> Flush(string folder)
    {
        var failed = new List<string>();
        foreach (string file in Directory.EnumerateFiles(folder, "*", Inside))
        {
            try { ToDisk(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed.Add($"{file} ({FailureText.Of(e)})"); }
        }
        return failed;
    }

    private static void ToDisk(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        file.Flush(flushToDisk: true);
    }
}
