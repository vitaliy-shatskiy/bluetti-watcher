namespace BluettiWatcher.Install;

/// <summary>The files of a folder another process holds open.</summary>
internal static class HeldFiles
{
    // winerror.h
    private const int AccessDenied = 5, SharingViolation = 32, LockViolation = 33;

    /// <summary>Their paths below the folder.</summary>
    public static IReadOnlyList<string> In(string folder, SearchOption depth) =>
        Directory.Exists(folder) ? [.. Directory.EnumerateFiles(folder, "*", depth).Where(IsHeld).Select(f => Path.GetRelativePath(folder, f))] : [];

    /// <summary>
    /// The problem of a refused rename or deletion of the folder: the file that is held, or the folder itself when a program
    /// works in it. Access denied with no held file is a matter of rights.
    /// </summary>
    public static InstallProblem? ProblemOf(Exception e, string folder)
    {
        int? code = FailureText.WindowsError(e);
        if (code is not (AccessDenied or SharingViolation or LockViolation)) return null;
        string held = string.Join(", ", In(folder, SearchOption.AllDirectories));
        if (held.Length == 0) return code == AccessDenied ? null : InstallProblem.FileHeld(folder);
        return InstallProblem.FileHeld(held);
    }

    private static bool IsHeld(string file)
    {
        try
        {
            using var _ = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }
}
