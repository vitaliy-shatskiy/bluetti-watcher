using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>Processes in memory; one in <see cref="Immortal"/> outlives <see cref="Kill"/>.</summary>
internal sealed class FakeFolderProcesses : IFolderProcesses
{
    public List<FolderProcess> Running { get; } = [];
    public HashSet<int> Immortal { get; } = [];

    public IReadOnlyList<FolderProcess> List(string folder) => [.. Running.Where(p => WindowsFolderProcesses.IsUnder(p.ExePath, folder))];

    public void Kill(string folder) => Running.RemoveAll(p => WindowsFolderProcesses.IsUnder(p.ExePath, folder) && !Immortal.Contains(p.Id));
}
