using System.Diagnostics;
using BluettiWatcher.Install.Windows;
using BluettiWatcher.Tests.PowerModeScript;

namespace BluettiWatcher.Tests.Install;

/// <summary>The seam: which processes Windows lists, how it writes the path of an exe, and that it lets the user end one.</summary>
[Trait("Category", "Integration")]
public sealed class WindowsFolderProcessesTests
{
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(10);

    [Fact]
    public void List_Folder_ProcessesWhoseExeLiesInIt()
    {
        string exe = Environment.ProcessPath!;   // this test run is a process of its own
        var processes = new WindowsFolderProcesses();
        Assert.Contains(new FolderProcess(Environment.ProcessId, exe), processes.List(Path.GetDirectoryName(exe)!));
        Assert.Empty(processes.List(Path.Combine(Path.GetTempPath(), "bluetti-nothing-runs-here")));
    }

    [Fact]
    public void End_ExeOutsideTheFolderOrOwnProcess_NotEnded()
    {
        string folder = Path.Combine(Pm.Tmp, "bluetti-kill-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string exe = Path.Combine(folder, "waits.exe");
        File.Copy(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"), exe);
        // it waits for a line that never comes, and ends with this test run
        using var waits = Process.Start(new ProcessStartInfo(exe, "/d /q /k ver") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
        try
        {
            WindowsFolderProcesses.End(waits.Id, folder + "-other");   // as an id that went to another program since it was listed
            new WindowsFolderProcesses(waits.Id).Kill(folder);
            Assert.False(waits.WaitForExit(TimeSpan.FromMilliseconds(100)));

            new WindowsFolderProcesses().Kill(folder);
            Assert.True(waits.WaitForExit(HangGuard));
            Assert.Equal(1, waits.ExitCode);
        }
        finally
        {
            if (!waits.HasExited) waits.Kill();
            waits.WaitForExit();
            Directory.Delete(folder, recursive: true);
        }
    }
}
