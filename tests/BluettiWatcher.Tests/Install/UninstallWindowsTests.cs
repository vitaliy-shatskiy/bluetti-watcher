using System.Diagnostics;
using BluettiWatcher.Install;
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
    public async Task A_real_logon_task_that_runs_is_ended_and_removed_with_its_files()
    {
        using var me = Process.GetCurrentProcess();
        Assert.SkipWhen(me.SessionId == 0, "an interactive task starts only in a signed-in user's session");
        using var test = new TestTask();
        _w.Installed();
        string conhost = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "conhost.exe");
        File.Copy(conhost, _w.Paths.ServiceExe, overwrite: true);   // a program without a window that waits for its child
        test.Tasks.Register(test.Name, TestTask.Xml(seconds: 30).Replace(conhost, _w.Paths.ServiceExe, StringComparison.Ordinal), TestTask.Sddl);
        test.Tasks.SetEnabled(test.Name, true);
        test.Tasks.Start(test.Name);
        using var service = await ServiceAsync();
        _w.World = _w.World with
        {
            Tasks = test.Tasks,
            MayChange = TaskAccess.MayChange,
            Processes = new EndedProcesses(),
            LogonTask = test.Name,
            UpdateTask = test.Name + "-update",
            BrokerTask = test.Name + "-broker",
            Delay = Task.Delay,
        };

        Assert.Equal(0, await _w.RunAsync(deleteData: true));

        Assert.True(service.HasExited);
        Assert.Null(test.Tasks.Read(test.Name));
        Assert.Equal(["home", "shared"], _w.Tree());
        Assert.Equal(["normal on 18940", "power-mode off", "shortcuts, bin there"], _w.Calls);
    }

    /// <summary>The program of the task, once the scheduler has started it; fails after 10 seconds.</summary>
    private async Task<Process> ServiceAsync()
    {
        for (int left = 200; ; left--)
        {
            if (new WindowsFolderProcesses().List(_w.Paths.Bin) is [var found, ..]) return Process.GetProcessById(found.Id);
            Assert.True(left > 0, "the task did not start its program");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>The real list; the end is the test's own, as the one of the product is tested in its own class.</summary>
    private sealed class EndedProcesses : IFolderProcesses
    {
        private readonly WindowsFolderProcesses _real = new();

        public IReadOnlyList<FolderProcess> List(string folder) => _real.List(folder);

        public void Kill(string folder)
        {
            foreach (var found in List(folder))
            {
                try { using var process = Process.GetProcessById(found.Id); process.Kill(); }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { continue; }   // gone by now
            }
        }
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

    // the service was started by hand: only the list of processes shows it, and Windows names it by the folder behind the link
    [Fact]
    public async Task A_service_without_its_task_behind_a_junction()
    {
        _w.Installed();
        string target = Path.Combine(_w.Root, "moved");
        Directory.Move(_w.Paths.Data, target);
        Junction(_w.Paths.Data, target);
        _w.Tasks.Delete(UninstallTestWorld.LogonTaskName);
        _w.Processes.Running.Clear();
        _w.Processes.Running.Add(new FolderProcess(7, Path.Combine(target, "bin", InstallPaths.ServiceExeName)));

        Assert.Equal(0, await _w.RunAsync());

        Assert.Empty(_w.Processes.Running);
        Assert.Contains("normal on 18940", _w.Calls);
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
