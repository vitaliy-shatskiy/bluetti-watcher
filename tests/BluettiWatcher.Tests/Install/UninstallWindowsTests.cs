using System.Diagnostics;
using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>
/// The seams of the uninstall: what the real Task Scheduler gives back of a task and lets go, and how Windows tells a
/// junction from a folder, show only against them.
/// </summary>
[Trait("Category", "Integration")]
public sealed class UninstallWindowsTests : IDisposable
{
    private readonly UninstallTestWorld _w = new();

    public void Dispose() => _w.Dispose();

    [Fact]
    public async Task A_real_logon_task_and_its_files_are_removed()
    {
        using var test = new TestTask();
        _w.Installed();
        string conhost = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "conhost.exe");
        test.Tasks.Register(test.Name, TestTask.Xml().Replace(conhost, _w.Paths.ServiceExe, StringComparison.Ordinal), TestTask.Sddl);
        test.Tasks.SetEnabled(test.Name, true);
        _w.World = _w.World with
        {
            Tasks = test.Tasks,
            Processes = new WindowsFolderProcesses(),
            LogonTask = test.Name,
            UpdateTask = test.Name + "-update",
            BrokerTask = test.Name + "-broker",
        };

        Assert.Equal(0, await _w.RunAsync(deleteData: true));

        Assert.Null(test.Tasks.Read(test.Name));
        Assert.Equal(["home", "shared"], _w.Tree());
        Assert.Equal(["power-mode off", "wake BluettiWatcherTestWake", "shortcuts, bin there"], _w.Calls);   // nothing ran from bin: no service to ask
    }

    [Fact]
    public async Task Junctions_inside_the_data_folder_are_unlinked_and_their_targets_stay()
    {
        _w.Installed();
        string target = Path.Combine(_w.Root, "mine");
        UninstallTestWorld.Put(Path.Combine(target, "sub", "photo.jpg"), "x");
        Junction(Path.Combine(_w.Paths.Bin, "plugins"), target);
        Junction(Path.Combine(_w.Paths.Data, "backup"), target);
        Junction(_w.Paths.PowerMode + "-x", target);

        Assert.Equal(0, await _w.RunAsync(deleteData: true));

        Assert.Equal(["home", "mine", @"mine\sub", @"mine\sub\photo.jpg = 78", "shared"], _w.Tree());
    }

    [Fact]
    public async Task A_data_folder_that_is_a_junction_is_unlinked_and_its_target_stays_whole()
    {
        _w.Installed();
        string target = Path.Combine(_w.Root, "moved");
        Directory.Move(_w.Paths.Data, target);
        Junction(_w.Paths.Data, target);
        string[] Files() => [.. Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];
        string[] before = Files();

        Assert.Equal(0, await _w.RunAsync(deleteData: true));

        Assert.False(Directory.Exists(_w.Paths.Data));
        Assert.Equal(before, Files());
        Assert.Contains($"its files stay in {target}", _w.Output.ToString(), StringComparison.Ordinal);
    }

    /// <summary>.NET makes symbolic links only, which need a right a user has not got.</summary>
    private static void Junction(string link, string target)
    {
        using var made = Process.Start(new ProcessStartInfo("cmd.exe", ["/d", "/c", "mklink", "/J", link, target]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        made.StandardOutput.ReadToEnd();
        made.WaitForExit();
        Assert.Equal(0, made.ExitCode);
    }
}
