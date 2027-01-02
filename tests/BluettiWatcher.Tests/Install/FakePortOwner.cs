using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

internal sealed class FakePortOwner : IPortOwner
{
    public Dictionary<int, FolderProcess> Owners { get; } = [];

    public FolderProcess? Find(int port) => Owners.GetValueOrDefault(port);
}
