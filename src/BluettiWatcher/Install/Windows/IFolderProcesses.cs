namespace BluettiWatcher.Install.Windows;

/// <summary>The processes that run from a folder: listed and ended.</summary>
internal interface IFolderProcesses
{
    /// <summary>
    /// Every process whose exe lies in <paramref name="folder"/> or below it. One whose path Windows does not tell this
    /// user (a protected process) is left out, so an empty list does not prove that no file there is in use. Throws
    /// <see cref="System.ComponentModel.Win32Exception"/> when the processes cannot be listed.
    /// </summary>
    IReadOnlyList<FolderProcess> List(string folder);

    /// <summary>
    /// Ends every process <see cref="List"/> names. One that is gone by then, or that cannot be ended, is no error: the
    /// caller lists again and names what is left.
    /// </summary>
    void Kill(string folder);
}
