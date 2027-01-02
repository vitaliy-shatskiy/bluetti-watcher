namespace BluettiWatcher.Install.Windows;

/// <summary>
/// Shortcut files (.lnk) by full path. A call Windows refuses throws
/// <see cref="System.ComponentModel.Win32Exception"/>; its NativeErrorCode is the Windows error or the HRESULT.
/// </summary>
internal interface IShortcuts
{
    /// <summary>Writes the shortcut, replacing the file there; its folder must exist.</summary>
    void Write(string path, Shortcut shortcut);

    /// <summary>The shortcut in the file; null when there is no such file.</summary>
    Shortcut? Read(string path);
}
