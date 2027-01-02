using System.ComponentModel;
using BluettiWatcher.Install;
using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>What <c>--install</c> answers and leaves, mode by mode.</summary>
public sealed class InstallerTests
{
    private static readonly InstallOptions Unattended = new(InstallMode.Unattended), Repair = new(InstallMode.Repair);

    private static string Version(InstallWorld world) => InstallWorld.In(world.Paths.Bin);

    // ---- an installation that works

    [Fact]
    public async Task Upgrade_NewVersionRuns_UserFilesUnchanged()
    {
        using var world = InstallWorld.Upgrade();
        Assert.Equal((InstallExit.Done, ""), (await world.RunAsync(), world.Error.ToString()));
        Assert.Equal(("v2", "bin", ScheduledTaskState.Running), (Version(world), world.Folders, world.TaskState));
        Assert.True(world.UserFilesAreAsTheyWere);
        Assert.Equal("# v2", InstallWorld.Read(Path.Combine(world.Paths.PowerMode, "power-mode.ps1")));
        // the shortcuts before the service stops, all the rest only after the new version answered
        Assert.Equal(["shortcuts 18940", "disable", "health 18940", "write power-mode.ps1", "wake BluettiWatcherWake", "grant", "apps 2.0.0 v2"],
            world.Trace.Where(s => s.Split(' ')[0] is "shortcuts" or "disable" or "health" or "wake" or "grant" or "apps" || s == "write power-mode.ps1"));
    }

    [Fact]
    public async Task FirstInstall_WritesAConfigTheServiceReads()
    {
        using var world = new InstallWorld();
        world.PutRelease(2);
        Assert.Equal(InstallExit.Done, await world.RunAsync());
        Assert.Equal(("v2", ScheduledTaskState.Running), (Version(world), world.TaskState));
        Assert.Empty(InstallConfig.Read(world.Paths).Problems);
        Assert.Null(StationConfig.Load(["--data-dir", world.Paths.Data]).Mac);
    }

    [Theory]
    [InlineData(null, 18950, 18950)]   // the installed task's port is kept
    [InlineData(19000, 18950, 19000)]
    [InlineData(null, null, 18940)]
    public async Task Port_GivenElseTheTasksElseTheUsual(int? given, int? installed, int expected)
    {
        using var world = new InstallWorld();
        world.PutRelease(2);
        if (installed is { } port) world.PutTask(port: port);
        Assert.Equal(InstallExit.Done, await world.RunAsync(new InstallOptions(Port: given)));
        Assert.Equal(expected, LogonTask.PortOf(world.Tasks.Read(InstallWorld.Task)!.Xml));
        Assert.Contains($"health {expected}", world.Trace);
        Assert.Contains($"shortcuts {expected}", world.Trace);
    }

    [Fact]
    public async Task Unattended_OnlyShortcutsThatExist()
    {
        using var world = InstallWorld.Upgrade();
        Assert.Equal(InstallExit.Done, await world.RunAsync(Unattended));
        Assert.Contains("shortcuts 18940 existing", world.Trace);
    }

    // Setup.exe /VERYSILENT is then the only installer the user ever runs
    [Fact]
    public async Task Unattended_FirstInstall_BothShortcuts()
    {
        using var world = new InstallWorld();
        world.PutRelease(2);
        Assert.Equal(InstallExit.Done, await world.RunAsync(Unattended));
        Assert.Contains("shortcuts 18940", world.Trace);
    }

    [Fact]
    public async Task OldVenvAndShortcutFailure_NotFatal()
    {
        using var world = InstallWorld.Upgrade();
        string venv = Path.Combine(world.Paths.Data, ".venv");
        Directory.CreateDirectory(venv);
        world.ShortcutProblems = ["the shortcut on the Desktop was not written"];
        world.Before = step => { if (step == "delete .venv") throw new IOException("held"); };
        Assert.Equal((InstallExit.Done, ""), (await world.RunAsync(), world.Error.ToString()));
        Assert.Contains("the shortcut on the Desktop was not written", world.Output.ToString(), StringComparison.Ordinal);
        Assert.Contains("delete it by hand", world.Output.ToString(), StringComparison.Ordinal);
        world.Before = null;
        Assert.Equal(InstallExit.Done, await world.RunAsync());
        Assert.False(Directory.Exists(venv));
    }

    // a folder that was a junction is where the processes really run from
    [Fact]
    public async Task ServiceRunsFromTheFolderBehindAJunction_EndedAndItsPortIsOurs()
    {
        using var world = InstallWorld.Upgrade();
        string behind = world.Paths.Data + "-behind";
        Directory.Move(world.Paths.Data, behind);
        await InstallPartsTests.JunctionAsync(world.Paths.Data, behind);
        try
        {
            var service = new FolderProcess(7, Path.Combine(behind, "bin", InstallPaths.ServiceExeName));
            world.Processes.Running.Add(service);
            world.Ports.Owners[InstallWorld.Port] = service;
            Assert.Equal((InstallExit.Done, ""), (await world.RunAsync(), world.Error.ToString()));
            Assert.Empty(world.Processes.Running);
            Assert.Equal("v2", InstallWorld.In(Path.Combine(behind, "bin")));
            Assert.Contains($"<Command>{world.Paths.ServiceExe}</Command>", world.Tasks.Read(InstallWorld.Task)!.Xml, StringComparison.Ordinal);
        }
        finally { Directory.Delete(world.Paths.Data); }   // the junction alone; the world deletes the rest
    }

    // ---- refused, nothing changed

    [Theory]
    [InlineData(false, InstallExit.DowngradeRefused, "v3")]
    [InlineData(true, InstallExit.Done, "v2")]
    public async Task InstalledIsNewer_RefusedUnlessAllowed(bool allow, int exit, string ends)
    {
        using var world = InstallWorld.Upgrade();
        InstallWorld.Put(world.Paths.Bin, 3);
        string before = world.Everything;
        Assert.Equal(exit, await world.RunAsync(Unattended with { AllowDowngrade = allow }));
        Assert.Equal(ends, Version(world));
        if (allow) return;
        File.Delete(world.Paths.LockFile);
        Assert.Equal(before, world.Everything);
        Assert.Empty(world.Trace);
        Assert.Equal("[downgrade] A newer version is installed already: 3.0.0", world.LastError);
    }

    [Fact]
    public async Task AnotherRunAtWork_ExitTwo_NothingChanged()
    {
        using var world = InstallWorld.Upgrade();
        using var other = InstallWorld.Upgrade();
        using (InstallLock.Take(world.Paths.LockFile))
        {
            Assert.Equal(InstallExit.CouldNotRun, await world.RunAsync());
            Assert.Equal(InstallExit.CouldNotRun, await world.RunAsync(Repair));
        }
        Assert.Empty(world.Trace);
        Assert.Equal("v1", Version(world));
        Assert.StartsWith("[busy] ", world.LastError, StringComparison.Ordinal);
        // and a run that starts while the first is in its health check
        int second = -1;
        world.Before = step => { if (step.StartsWith("health", StringComparison.Ordinal)) second = InstallLock.Take(world.Paths.LockFile) is null ? InstallExit.CouldNotRun : 0; };
        Assert.Equal((InstallExit.Done, InstallExit.CouldNotRun), (await world.RunAsync(), second));
    }

    [Theory]
    [InlineData("bin")]
    [InlineData("bin.new")]
    [InlineData("bin.old")]
    public async Task StartedFromTheInstallation_Refused(string folder)
    {
        using var world = InstallWorld.Upgrade();
        string bin = Path.Combine(world.Paths.Data, folder);
        InstallWorld.Put(bin, 1);
        string before = world.Everything;
        Assert.Equal(InstallExit.CouldNotRun, await world.RunAsync(exe: Path.Combine(bin, InstallPaths.ExeName)));
        Assert.StartsWith("[in-place] ", world.LastError, StringComparison.Ordinal);
        Assert.Equal(before, world.Everything);
    }

    [Theory]
    [InlineData("bluetti-watcher")]
    [InlineData(@"C:\")]
    public async Task NoFolderToInstallInto_Refused(string data)
    {
        using var world = InstallWorld.Upgrade();
        var target = new InstallTarget(new InstallPaths(data), Path.Combine(world.ReleaseBin, InstallPaths.ExeName), InstallWorld.Task, InstallWorld.UserSid);
        Assert.Equal(InstallExit.CouldNotRun, await new Installer(target, world.Seams, new InstallOptions(), world.Output, world.Error).RunAsync());
        Assert.Contains("is no folder to install into", world.LastError, StringComparison.Ordinal);
        Assert.Empty(world.Trace);
    }

    [Theory]
    [InlineData(false, false, InstallExit.CouldNotRun)]
    [InlineData(true, false, InstallExit.CouldNotRun)]   // it may not even be read
    [InlineData(false, true, InstallExit.Failed)]
    public async Task TaskRegisteredElevated_NothingChanged_AdministratorAsked(bool unreadable, bool dryRun, int exit)
    {
        using var world = InstallWorld.Upgrade();
        world.PutTask(accessList: InstallWorld.ElevatedList);
        string before = world.Everything;
        if (unreadable) world.Tasks.OnRead = () => throw new Win32Exception(5);
        Assert.Equal(exit, await world.RunAsync(new InstallOptions(DryRun: dryRun)));
        world.Tasks.OnRead = null;
        File.Delete(world.Paths.LockFile);
        Assert.Equal(before, world.Everything);
        Assert.Empty(world.Trace);
        Assert.Equal("[needs-admin] The scheduled task of Bluetti Watcher was made with administrator rights. Run Setup once as administrator", world.LastError);
    }

    [Fact]
    public async Task TaskRegisteredElevated_ElevatedRun_InstallsAndGivesTheUserTheTask()
    {
        using var world = InstallWorld.Upgrade();
        world.PutTask(accessList: InstallWorld.ElevatedList);
        world.Accounts.Add("S-1-5-32-544");   // Administrators
        Assert.Equal((InstallExit.Done, "v2"), (await world.RunAsync(), Version(world)));
        Assert.Equal(InstallWorld.AccessList, world.Tasks.Read(InstallWorld.Task)?.Sddl);
    }

    [Theory]
    [InlineData("S-1-5-21-1-2-3-1002", false, InstallExit.CouldNotRun)]
    [InlineData("S-1-5-21-1-2-3-1002", true, InstallExit.Failed)]
    [InlineData(null, false, InstallExit.Done)]   // a service, a CI runner
    public async Task StartedAsAnotherAccountThanTheSignedInOne_NothingChanged(string? signedIn, bool dryRun, int exit)
    {
        using var world = InstallWorld.Upgrade();
        world.SessionUser = signedIn;
        string before = world.Everything;
        Assert.Equal(exit, await world.RunAsync(new InstallOptions(DryRun: dryRun)));
        if (signedIn is null) return;
        Assert.Equal(before, world.Everything);
        Assert.Empty(world.Trace);
        Assert.StartsWith("[other-user] ", world.LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PortTaken_ProgramNamed()
    {
        using var world = InstallWorld.Upgrade();
        world.Ports.Owners[InstallWorld.Port] = new FolderProcess(42, @"C:\other\server.exe");
        Assert.Equal(InstallExit.CouldNotRun, await world.RunAsync());
        Assert.Equal(@"[port-taken] Port 18940 is used by another program: C:\other\server.exe", world.LastError);
        world.Ports.Owners[InstallWorld.Port] = new FolderProcess(42, "");
        await world.RunAsync();
        Assert.Equal("[port-taken] Port 18940 is used by another program: process 42", world.LastError);
        Assert.Empty(world.Trace);
    }

    [Fact]
    public async Task ExeInAFolderOfOtherThings_NotCopied()
    {
        using var world = InstallWorld.Upgrade();
        await using (var large = new FileStream(Path.Combine(world.ReleaseBin, "film.mp4"), FileMode.Create)) large.SetLength((256L << 20) + 1);
        Assert.Equal(InstallExit.CouldNotRun, await world.RunAsync());
        Assert.Contains("holds more than a release", world.LastError, StringComparison.Ordinal);
        Assert.Equal("v1", Version(world));
    }

    [Fact]
    public async Task ReleaseIncomplete_Refused()
    {
        using var world = InstallWorld.Upgrade();
        Directory.Delete(Path.Combine(world.ReleaseBin, "..", "power-mode"), recursive: true);
        Assert.Equal(InstallExit.CouldNotRun, await world.RunAsync());
        Assert.Contains("unpack the whole release", world.LastError, StringComparison.Ordinal);
    }

    // ---- an installation that fails

    [Theory]
    [InlineData(false, false, InstallExit.Failed)]
    [InlineData(true, false, InstallExit.NoHealthAnswer)]
    [InlineData(false, true, InstallExit.Failed)]
    [InlineData(true, true, InstallExit.FailedAfterSwap)]
    public async Task FailureAfterTheSwap_PreviousRuns_ExitByMode(bool unattended, bool registrationFails, int exit)
    {
        using var world = InstallWorld.Upgrade();
        if (registrationFails) world.Before = step => { if (step == "register") throw new Win32Exception(5); };
        else world.Healthy = () => false;
        Assert.Equal(exit, await world.RunAsync(unattended ? Unattended : null));
        Assert.Equal(("v1", "bin", ScheduledTaskState.Running), (Version(world), world.Folders, world.TaskState));
        Assert.False(File.Exists(world.Paths.DisabledTaskMarker));
        Assert.True(world.UserFilesAreAsTheyWere);
        Assert.Contains("the previous version is back", world.Error.ToString(), StringComparison.Ordinal);
        Assert.StartsWith(registrationFails ? "[task-refused] " : "[no-answer] ", world.LastError, StringComparison.Ordinal);
        // the older exe keeps its own scripts, and the user still gets the rights on the task
        Assert.False(Directory.Exists(world.Paths.PowerMode));
        Assert.Contains("grant", world.Trace);
        Assert.DoesNotContain(world.Trace, s => s.StartsWith("apps", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DiskFullWhileCopying_ServiceNeverStopped_HalfCopyRemoved()
    {
        using var world = InstallWorld.Upgrade();
        world.Before = step =>
        {
            if (step != "copy bin bin.new") return;
            InstallWorld.Put(world.Paths.Staging, 2);
            throw new IOException("IO_DiskFull", unchecked((int)0x80070070));   // ERROR_DISK_FULL
        };
        Assert.Equal(InstallExit.Failed, await world.RunAsync(Unattended));
        Assert.Equal(("", "v1", "bin"), (world.ServiceSteps, Version(world), world.Folders));
        Assert.Contains("the installed version was not touched", world.Error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("IO_DiskFull", world.Error.ToString(), StringComparison.Ordinal);
        Assert.StartsWith("[disk-full] ", world.LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ServiceWillNotEnd_LastLineNamesTheProcess()
    {
        using var world = InstallWorld.Upgrade();
        world.Processes.Running.Add(new FolderProcess(7, world.Paths.ServiceExe));
        world.Processes.Immortal.Add(7);
        Assert.Equal(InstallExit.Failed, await world.RunAsync(Unattended));
        Assert.Equal("[file-held] A file of Bluetti Watcher is in use: BluettiWatcherService (pid 7)", world.LastError);
    }

    // no entry in Windows Settings would remove it
    [Theory]
    [InlineData(false, false, InstallExit.Failed, "[no-answer] The program did not answer, so it was removed again")]
    [InlineData(true, false, InstallExit.NoHealthAnswer, "[no-answer] The program did not answer, so it was removed again")]
    [InlineData(false, true, InstallExit.Failed, "[task-refused] Windows refused the scheduled task of Bluetti Watcher")]
    public async Task FirstInstallFails_RemovedAgain_ConfigStays(bool unattended, bool registrationFails, int exit, string lastLine)
    {
        using var world = new InstallWorld();
        world.PutRelease(2);
        if (registrationFails) world.Before = step => { if (step == "register") throw new Win32Exception(5); };
        else world.Healthy = () => { world.Processes.Running.Add(new FolderProcess(7, world.Paths.ServiceExe)); return false; };
        Assert.Equal((exit, lastLine), (await world.RunAsync(unattended ? Unattended : null), world.LastError));
        Assert.Equal(("", null, 0), (world.Folders, world.TaskState, world.Processes.Running.Count));
        Assert.Equal(["config.json", "install.lock"], Directory.EnumerateFileSystemEntries(world.Paths.Data).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal("no shortcuts", world.Trace[^1]);
    }

    // "the previous version is back" would be a lie
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoHealthAnswerAndNoWayBack_NotCalledNoAnswer(bool first)
    {
        using var world = first ? new InstallWorld() : InstallWorld.Upgrade();
        world.PutRelease(2);
        world.Healthy = () => false;
        world.Before = step => { if (step is "move bin bin.failed" or "delete bin") throw new IOException("refused"); };
        Assert.Equal(InstallExit.NoHealthAnswer, await world.RunAsync(Unattended));
        Assert.Equal("v2 unverified", Version(world));
        Assert.StartsWith("[failed] the new version did not answer the health check; ", world.LastError, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("wake")]
    [InlineData("grant")]
    [InlineData("write power-mode.ps1")]
    [InlineData("apps")]
    public async Task StepAfterTheHealthCheckFails_NewVersionStays_OthersDone(string step)
    {
        using var world = InstallWorld.Upgrade();
        if (step == "wake") world.WakeProblem = "foreign";
        else if (step == "grant") world.GrantProblem = "denied";
        else if (step == "apps") world.AppsProblem = "held: the exe";
        else world.Before = s => { if (s == step) throw new IOException("held"); };
        Assert.Equal(InstallExit.InstalledWithWarning, await world.RunAsync(Unattended));
        Assert.Equal("v2", Version(world));
        // the wizard shows what follows the last ": ", and that is the whole detail
        Assert.StartsWith("[warning] Bluetti Watcher is installed and runs, but a later step failed: ", world.LastError, StringComparison.Ordinal);
        Assert.Equal(2, world.LastError.Split(": ").Length);
        Assert.Contains("wake BluettiWatcherWake", world.Trace);
        Assert.Contains("grant", world.Trace);
        Assert.Contains("apps 2.0.0 v2", world.Trace);
    }

    // ---- repair

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task Repair_OtherVersionInstalled_RunsAndNothingIsSwappedIn(bool? task)
    {
        using var world = InstallWorld.Upgrade();
        world.Tasks.Delete(InstallWorld.Task);
        if (task is { } enabled) world.PutTask(enabled);
        Assert.Equal(InstallExit.Done, await world.RunAsync(Repair));
        Assert.Equal(("v1", ScheduledTaskState.Running), (Version(world), world.TaskState));
        Assert.DoesNotContain(world.Trace, s => s.StartsWith("move", StringComparison.Ordinal) || s.StartsWith("wake", StringComparison.Ordinal) || s.StartsWith("shortcuts", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Repair_ThisReleaseInstalled_LaterStepsAgain()
    {
        using var world = InstallWorld.Upgrade();
        InstallWorld.Put(world.Paths.Bin, 2);
        InstallWorld.Put(world.Paths.Previous, 1);
        Assert.Equal(InstallExit.Done, await world.RunAsync(Repair));
        Assert.Equal(("v2", "bin"), (Version(world), world.Folders));
        Assert.Equal(["write power-mode.ps1", "wake BluettiWatcherWake", "grant", "apps 2.0.0 v2"], world.Trace.SkipWhile(s => s != "write power-mode.ps1"));
    }

    [Theory]
    [InlineData(true, InstallExit.Done, "v2")]
    [InlineData(false, InstallExit.NoHealthAnswer, "v2 unverified")]
    public async Task Repair_FirstInstallCutInItsHealthCheck_ItsAnswerDecides(bool healthy, int exit, string ends)
    {
        using var world = new InstallWorld();
        world.PutRelease(2);
        InstallWorld.Put(world.Paths.Bin, 2, unverified: true);
        world.Healthy = () => healthy;
        Assert.Equal((exit, ends), (await world.RunAsync(Repair), Version(world)));
    }

    // a refusal here would meet the update's every next run
    [Fact]
    public async Task Repair_TaskRegisteredElevated_TheRestIsStillRepaired()
    {
        using var world = InstallWorld.Upgrade();
        world.PutTask(accessList: InstallWorld.ElevatedList);
        InstallWorld.Put(world.Paths.Bin, 2);
        world.GrantProblem = "denied";
        Assert.Equal(InstallExit.InstalledWithWarning, await world.RunAsync(Repair));
        Assert.Contains("wake BluettiWatcherWake", world.Trace);
    }

    [Fact]
    public async Task Repair_NothingInstalled_SaysSo()
    {
        using var world = new InstallWorld();
        world.PutRelease(2);
        Assert.Equal(InstallExit.Failed, await world.RunAsync(Repair));
        Assert.Contains("there is no ", world.LastError, StringComparison.Ordinal);
    }

    // ---- the dry run

    [Theory]
    [InlineData(nameof(InstallMode.Attended), "swap, the only downtime")]
    [InlineData(nameof(InstallMode.Unattended), "write the shortcuts that exist")]
    [InlineData(nameof(InstallMode.Repair), "nothing new is swapped in")]
    public async Task DryRun_PrintsStepsAndPending_ChangesNothing(string mode, string says)
    {
        using var world = InstallWorld.Upgrade();
        InstallWorld.Put(world.Paths.Previous, 0);
        InstallWorld.Write(Path.Combine(world.Paths.Bin, InstallPaths.UnverifiedName), "x");
        string before = world.Everything;
        Assert.Equal(InstallExit.Done, await world.RunAsync(new InstallOptions(Enum.Parse<InstallMode>(mode), DryRun: true)));
        Assert.Contains(says, world.Output.ToString(), StringComparison.Ordinal);
        Assert.Contains("pending: ", world.Output.ToString(), StringComparison.Ordinal);
        Assert.Equal(before, world.Everything);
        Assert.Empty(world.Trace);
    }

    [Theory]
    [InlineData(false, InstallExit.Failed)]
    [InlineData(true, InstallExit.DowngradeRefused)]
    public async Task DryRun_Blocked_SaysWhatBlocks(bool newerInstalled, int exit)
    {
        using var world = InstallWorld.Upgrade();
        if (newerInstalled) InstallWorld.Put(world.Paths.Bin, 3);
        else world.Ports.Owners[InstallWorld.Port] = new FolderProcess(42, @"C:\other\server.exe");
        Assert.Equal(exit, await world.RunAsync(new InstallOptions(DryRun: true)));
        Assert.Contains(newerInstalled ? "[downgrade] " : "[port-taken] ", world.LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DryRun_NothingInstalled_NoFolderMade()
    {
        using var world = new InstallWorld();
        world.PutRelease(2);
        Directory.Delete(world.Paths.Data);
        Assert.Equal(InstallExit.Done, await world.RunAsync(new InstallOptions(DryRun: true)));
        Assert.False(Directory.Exists(world.Paths.Data));
    }
}
