using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using BluettiWatcher.Install;
using BluettiWatcher.Install.Windows;
using BluettiWatcher.Io;
using BluettiWatcher.Tests.Install;
using BluettiWatcher.Update;

namespace BluettiWatcher.Tests.Update;

/// <summary>The seams of a hand-over: PowerShell, the real Task Scheduler and a real child process, each with a stand-in for the exe.</summary>
[Trait("Category", "Integration")]
public sealed class UpdateHandOverTests(StandInRelease release) : IClassFixture<StandInRelease>
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    // an installed 2.2.0: the line is the one of its UpdateInstaller.StartAsync, and it tells by the exit code and the last line
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Forwarder_StartedAs220Does_PassesTheCommandAndItsExitCode(int exit)
    {
        string pkg = release.Unpack($"forwarded {exit}", exit);
        var r = await new ProcessRunner().RunAsync("pwsh", ["-NoProfile", "-NonInteractive", "-File", Path.Combine(pkg, "tools", "update-run.ps1"), "-Register"], Limit, TestContext.Current.CancellationToken);
        Assert.Equal((exit, false), (r.ExitCode, r.TimedOut));
        Assert.Equal("the stand-in's line", r.Lines[^1]);
        Assert.StartsWith("--update-register ", await File.ReadAllTextAsync(StandInRelease.SaidIn(pkg), TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    // the service holds the exe open while it starts it: Windows has to allow that start
    [Fact]
    public async Task Service_StartsTheExeItHasChecked()
    {
        string data = Path.GetDirectoryName(release.Unpack("service"))!;
        var paths = new UpdateRunPaths(new InstallPaths(data), Ux.V221);
        string folder = Path.GetDirectoryName(paths.Package)!;
        Directory.CreateDirectory(folder);
        Directory.Move(Path.Combine(data, "pkg"), paths.Package);
        string zip = Path.Combine(folder, "bw.zip");
        await ZipFile.CreateFromDirectoryAsync(paths.Package, zip, TestContext.Current.CancellationToken);
        var log = new List<string>();
        var installer = new UpdateInstaller(new StationConfig { DataDir = data }, new ProcessRunner(), log.Add, data, tasks: new FakeScheduledTasks());
        bool? started = await installer.StartAsync(Ux.Manifest(await File.ReadAllBytesAsync(zip, TestContext.Current.CancellationToken)), TestContext.Current.CancellationToken);
        Assert.True(started == true, string.Join('|', log));
        Assert.StartsWith("--update-register ", await File.ReadAllTextAsync(StandInRelease.SaidIn(paths.Package), TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Task_RegisteredAndStarted_RunsTheExeWithoutAWindow()
    {
        using var me = Process.GetCurrentProcess();
        Assert.SkipWhen(me.SessionId == 0, "an interactive task starts only in a signed-in user's session");
        using var task = new TestTask();
        string data = Path.GetDirectoryName(release.Unpack("task"))!;
        var paths = new UpdateRunPaths(new InstallPaths(data), Ux.V221);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.Package)!);
        Directory.Move(Path.Combine(data, "pkg"), paths.Package);
        await File.WriteAllTextAsync(paths.Request, $$"""{"version":"2.2.1","from":"2.2.0","port":18977,"auto":false,"requestedAt":"2026-12-30T12:00:00Z"}""", TestContext.Current.CancellationToken);
        using var user = System.Security.Principal.WindowsIdentity.GetCurrent();
        using var said = new StringWriter(CultureInfo.InvariantCulture);
        var ports = new UpdateRunPorts(task.Tasks, (_, _) => throw new InvalidOperationException("no installer expected"), () => TimeSpan.Zero, TimeProvider.System, user.User!.Value, () => TestTask.Sddl) { TemporaryTask = task.Name };
        Assert.True(new UpdateSupervisor(paths, ports, said).Register() == UpdateSupervisor.Done, said.ToString());

        Assert.True(UpdateInstaller.HasFullControl(task.Tasks.Read(task.Name)!.Sddl, new HashSet<string> { user.User.Value }));   // as Windows writes the list
        string file = StandInRelease.SaidIn(paths.Package);
        for (int left = 200; left > 0 && !File.Exists(file); left--) await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal("--update-run window=False", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
        // The stand-in lies in a folder the fixture deletes: its task has to be over.
        for (int left = 200; left > 0 && task.Tasks.Read(task.Name)!.State == ScheduledTaskState.Running; left--) await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(ScheduledTaskState.Ready, task.Tasks.Read(task.Name)!.State);
    }

    private static string System32(string name) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), name);

    private static async Task<(int? Code, string Lines)> InstallAsync(string command, TimeSpan limit)
    {
        var lines = new System.Collections.Concurrent.ConcurrentBag<string>();
        int? code = await InstallerProcess.RunAsync(System32("cmd.exe"), ["/d", "/c", command], Path.GetTempPath(), lines.Add, limit);
        return (code, string.Join('|', lines.Select(l => l.Trim()).Order(StringComparer.Ordinal)));
    }

    [Fact]
    public async Task Installer_ItsLinesAndExitCode_ComeBack() =>
        Assert.Equal((3, "error|out"), await InstallAsync("echo out& echo error>&2& exit 3", Limit));

    [Fact]
    public async Task Installer_ThatHangs_IsEndedWithWhatItStarted()
    {
        string folder = Path.Combine(Path.GetTempPath(), "bluetti-watcher-hang-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string waiter = Path.Combine(folder, "waiter.exe");
            File.Copy(System32("ping.exe"), waiter);
            var (code, lines) = await InstallAsync($"echo started& {waiter} -n 600 127.0.0.1", TimeSpan.FromSeconds(1));
            Assert.Equal((null, true), (code, lines.Contains("started", StringComparison.Ordinal)));
            Assert.Empty(new WindowsFolderProcesses().List(folder));
        }
        finally { await DeleteAsync(folder); }
    }

    // what it left behind holds its output open: nothing more is to come from the installer itself
    [Fact]
    public async Task Installer_ThatLeavesAProcessBehind_IsNotWaitedForToTheLimit()
    {
        var (code, lines) = await InstallAsync("echo done& start /b ping.exe -n 6 127.0.0.1", TimeSpan.FromSeconds(5));
        Assert.Equal(0, code);
        Assert.Contains("done", lines, StringComparison.Ordinal);
    }

    /// <summary>Windows lets go of an ended process's exe a moment later.</summary>
    private static async Task DeleteAsync(string folder)
    {
        for (int left = 100; ; left--)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
                return;
            }
            catch (Exception e) when (left > 0 && e is IOException or UnauthorizedAccessException) { await Task.Delay(50, CancellationToken.None); }
        }
    }
}
