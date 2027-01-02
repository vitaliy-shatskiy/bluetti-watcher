namespace BluettiWatcher.Install.Windows;

internal sealed class WindowsPortOwner : IPortOwner
{
    public FolderProcess? Find(int port) => throw new NotSupportedException();
}
