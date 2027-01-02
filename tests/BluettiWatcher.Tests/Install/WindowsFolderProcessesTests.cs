using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>The seam: which processes Windows lists and how it writes the path of an exe.</summary>
[Trait("Category", "Integration")]
public sealed class WindowsFolderProcessesTests
{
    [Fact]
    public void The_processes_of_a_folder_are_those_whose_exe_lies_in_it()
    {
        string exe = Environment.ProcessPath!;   // this test run is a process of its own
        var processes = new WindowsFolderProcesses();
        Assert.Contains(new FolderProcess(Environment.ProcessId, exe), processes.List(Path.GetDirectoryName(exe)!));
        Assert.Empty(processes.List(Path.Combine(Path.GetTempPath(), "bluetti-nothing-runs-here")));
    }
}
