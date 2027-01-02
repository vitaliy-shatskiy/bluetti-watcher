using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>Processes in memory, each question and each kill told first.</summary>
internal sealed class HookedProcesses(FakeFolderProcesses processes, Action<string> before) : IFolderProcesses
{
    public IReadOnlyList<FolderProcess> List(string folder)
    {
        before("list");
        return processes.List(folder);
    }

    public void Kill(string folder)
    {
        before("kill");
        processes.Kill(folder);
    }
}
