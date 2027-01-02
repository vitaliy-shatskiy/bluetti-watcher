using System.Security;
using Microsoft.Win32;

namespace BluettiWatcher.Install;

/// <summary>The program in Windows Settings > Apps. Setup.exe writes the entry; an update by the page's button changes only its version.</summary>
internal static class AppsEntry
{
    /// <summary>Inno Setup's id of this product (AppId in the setup script) with the ending Inno gives its key.</summary>
    public const string Id = "{6E0B3C55-4B0E-4D0B-9C9B-2B7C1B7A5D21}_is1";
    /// <summary>Below HKEY_CURRENT_USER.</summary>
    public const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + Id;

    /// <summary>Sets the version of an entry that is there; null when that is done or there is none, else why not.</summary>
    public static string? SetVersion(string keyPath, Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
            key?.SetValue("DisplayVersion", version.ToString());
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { return FailureText.Of(e); }
    }
}
