namespace BluettiWatcher.Install.Windows;

/// <summary>Who listens on a port of 127.0.0.1.</summary>
internal interface IPortOwner
{
    /// <summary>
    /// The process that listens on 127.0.0.1:<paramref name="port"/> (or on every address at that port); null when none
    /// does. Its path is empty when Windows does not tell it.
    /// </summary>
    FolderProcess? Find(int port);
}
