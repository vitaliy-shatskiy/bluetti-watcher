using System.Security;
using Microsoft.Win32;

namespace BluettiWatcher.Install;

/// <summary>
/// The program in Windows Settings > Apps. Setup.exe writes the entry and keeps an exe of ours beside its uninstaller, which
/// always uninstalls with that one; an update by the page's button changes only the version and that exe.
/// </summary>
internal static class AppsEntry
{
    /// <summary>Inno Setup's id of this product (AppId in the setup script) with the ending Inno gives its key.</summary>
    public const string Id = "{6E0B3C55-4B0E-4D0B-9C9B-2B7C1B7A5D21}_is1";
    /// <summary>Below HKEY_CURRENT_USER.</summary>
    public const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + Id;

    /// <summary>
    /// Sets the version of an entry that is there, and replaces the exe in Setup's own folder when it has one; null when that
    /// is done or there is no entry, else why not.
    /// </summary>
    public static string? Update(string keyPath, Version version, string exe, IInstallFiles files)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(files);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
            if (key is null) return null;
            key.SetValue("DisplayVersion", version.ToString());
            string[] kept = [.. new[] { key.GetValue("InstallLocation") as string, FolderOf(key.GetValue("UninstallString") as string) }
                .OfType<string>().Where(Path.IsPathFullyQualified).Select(folder => Path.Combine(folder, InstallPaths.ExeName))];
            if (kept.FirstOrDefault(File.Exists) is { } copy) files.CopyFile(exe, copy);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { return FailureText.Of(e); }
    }

    /// <summary>The folder of the program of a command line, which Inno Setup writes in quotes.</summary>
    private static string? FolderOf(string? command) => Path.GetDirectoryName(command?.Trim().TrimStart('"').Split('"')[0]);
}
