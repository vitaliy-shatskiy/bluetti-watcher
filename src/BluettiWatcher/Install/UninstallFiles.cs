namespace BluettiWatcher.Install;

/// <summary>Deletes what an installation left on the disk.</summary>
internal static class UninstallFiles
{
    /// <summary>
    /// Deletes the file, or the folder with all in it, and returns each that stayed, with the reason: one that is held never
    /// keeps the rest. A junction or a symbolic link is removed itself; what it points at is never opened.
    /// </summary>
    public static IReadOnlyList<(string Path, string Why)> Delete(string path)
    {
        var left = new List<(string Path, string Why)>();
        Delete(path, left);
        return left;
    }

    private static void Delete(string path, List<(string Path, string Why)> left)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            bool folder = attributes.HasFlag(FileAttributes.Directory);
            bool link = attributes.HasFlag(FileAttributes.ReparsePoint);
            int before = left.Count;
            if (folder && !link)
            {
                foreach (string entry in Directory.GetFileSystemEntries(path)) Delete(entry, left);
                if (left.Count > before) return;   // the file that stays is named, not each folder above it
            }
            if (!link && attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            if (folder) Directory.Delete(path);
            else File.Delete(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return; }   // gone already
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { left.Add((path, FailureText.Of(e))); }
    }

    /// <summary>Whether the folder is there and is a junction or a symbolic link.</summary>
    public static bool IsLink(string folder) =>
        new DirectoryInfo(folder) is { Exists: true } found && found.Attributes.HasFlag(FileAttributes.ReparsePoint);
}
