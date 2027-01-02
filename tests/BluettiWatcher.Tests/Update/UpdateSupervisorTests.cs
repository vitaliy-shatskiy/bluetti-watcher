using System.ComponentModel;
using BluettiWatcher.Install;
using BluettiWatcher.Io;
using BluettiWatcher.Update;

namespace BluettiWatcher.Tests.Update;

/// <summary>The rules of an update run, on files in a temp folder; the tasks, the clock and the installer are the test's.</summary>
public sealed class UpdateSupervisorTests : IDisposable
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), "bluetti-watcher-run-" + Guid.NewGuid().ToString("N"));
    private readonly UpdateRunWorld _world;

    public UpdateSupervisorTests() => _world = UpdateRunWorld.Create(_data);

    public void Dispose()
    {
        _world.Said.Dispose();
        Directory.Delete(_data, recursive: true);
    }

    private static string Verdict(string outcome, string? reason, string? warning = null) =>
        $$"""{"outcome":"{{outcome}}","from":"2.2.0","to":"2.2.1","reason":{{Quoted(reason)}},"warning":{{Quoted(warning)}}}""";

    private static string Quoted(string? text) => text is null ? "null" : $"\"{text}\"";

    /// <summary>The service's reader, as 2.2.0 has it too.</summary>
    private UpdateInstaller.Result? AsTheServiceReadsIt() =>
        new UpdateInstaller(new StationConfig { DataDir = _data }, new ProcessRunner(), _ => { }, _data, tasks: _world.Tasks).ReadResult();

    private void Answers(int? code) => _world.Install = (_, _) => Task.FromResult(code);

    [Fact]
    public async Task Run_Request_InstallsItAndIsOver()
    {
        Assert.Equal(UpdateSupervisor.Done, await _world.RunAsync());
        Assert.Equal(["--install --unattended --port 18977"], _world.Arguments);
        Assert.Equal((UpdateRunWorld.New, true), (_world.Exe, _world.IsOver));
        Assert.Equal(Verdict("updated", null), _world.Result);
        Assert.Equal(new UpdateInstaller.Result(Ux.V221, null), AsTheServiceReadsIt());
        Assert.Equal(["save the run", "write the result", "delete running.json", "delete BluettiWatcherUpdate"], _world.Steps.TakeLast(4));   // the task goes last
        Assert.Contains(" installed\n", _world.Log, StringComparison.Ordinal);
        Assert.Contains("the installer ended with exit code 0", _world.Log, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(InstallExit.NoHealthAnswer, "rolled-back", "health", "health")]
    [InlineData(InstallExit.FailedAfterSwap, "rolled-back", "installer-failed", "installer-failed")]
    [InlineData(InstallExit.Failed, "unchanged", "installer-failed", "installer-failed")]
    [InlineData(InstallExit.CouldNotRun, "unchanged", "installer-failed", "installer-failed")]   // another install run holds the lock
    [InlineData(InstallExit.DowngradeRefused, "unchanged", "installer-failed", "installer-failed")]
    public async Task Run_InstallerLeavesTheOldVersion_SaysWhy(int code, string outcome, string reason, string read)
    {
        Answers(code);
        Assert.Equal(UpdateSupervisor.Done, await _world.RunAsync());
        Assert.Equal((UpdateRunWorld.Old, true), (_world.Exe, _world.IsOver));
        Assert.Equal(Verdict(outcome, reason), _world.Result);
        Assert.Equal(new UpdateInstaller.Result(Ux.V221, read), AsTheServiceReadsIt());
    }

    [Theory]
    [InlineData(InstallExit.Failed)]
    [InlineData(InstallExit.InstalledWithWarning)]
    [InlineData(InstallExit.NoHealthAnswer)]   // whatever it says: the new version is in and passed
    public async Task Run_LaterStepFails_IsUpdatedWithAWarning(int code)
    {
        var swap = _world.Install;
        _world.Install = async (arguments, say) =>
        {
            await swap(arguments, say);
            return code;
        };
        Assert.Equal(UpdateSupervisor.Done, await _world.RunAsync());
        Assert.Equal((UpdateRunWorld.New, true), (_world.Exe, _world.IsOver));
        Assert.Equal(Verdict("updated", null, "step-failed"), _world.Result);
        Assert.Equal(new UpdateInstaller.Result(Ux.V221, null, Warning: true), AsTheServiceReadsIt());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]   // at its own limit, and the last words say so
    public async Task Run_InstallerHangs_TheNextRunRepairsAndSaysSo(bool stopsItself)
    {
        var swap = _world.Install;
        _world.Install = (_, say) =>
        {
            if (stopsItself) say(InstallProblem.TimedOut(new InstallOptions(InstallMode.Unattended).Limit).ToString());
            return Task.FromResult<int?>(stopsItself ? InstallExit.Failed : null);
        };
        Assert.Equal(UpdateSupervisor.NotYet, await _world.RunAsync());
        Assert.Equal((true, null), (_world.TaskThere, _world.Result));
        _world.Install = swap;
        Assert.Equal(UpdateSupervisor.Done, await _world.RunAsync());
        Assert.Equal("--install --repair --port 18977", _world.Arguments[^1]);
        Assert.Equal((UpdateRunWorld.Old, true), (_world.Exe, _world.IsOver));
        Assert.Equal(Verdict("repaired", "hung"), _world.Result);
        Assert.Equal(new UpdateInstaller.Result(Ux.V221, "hung"), AsTheServiceReadsIt());
    }

    [Theory]
    [InlineData(10.1, 86400)]
    [InlineData(4320, 864000)]   // days later, Windows runs on
    [InlineData(-5, 86400)]      // from the future
    [InlineData(2, 30)]          // older than the start of Windows: the mains went in between
    public async Task Run_StaleRequest_InstallsNothing(double minutesAgo, int uptimeSec)
    {
        _world.Request(minutesAgo: minutesAgo);
        _world.Uptime = TimeSpan.FromSeconds(uptimeSec);
        Assert.Equal(UpdateSupervisor.Done, await _world.RunAsync());
        Assert.Equal(["--install --repair --port 18977"], _world.Arguments);
        Assert.Equal((UpdateRunWorld.Old, true), (_world.Exe, _world.IsOver));
        Assert.Equal(Verdict("unchanged", "interrupted"), _world.Result);
        Assert.Equal(new UpdateInstaller.Result(Ux.V221, "interrupted", Begun: false), AsTheServiceReadsIt());
    }

    // another install run holds the lock: the run after it must not call the version one that failed
    [Fact]
    public async Task Run_StaleRequestAndRepairThatDidNotRun_StillSaysItNeverBegan()
    {
        var swap = _world.Install;
        _world.Request(minutesAgo: 20);
        Answers(InstallExit.CouldNotRun);
        Assert.Equal(UpdateSupervisor.NotYet, await _world.RunAsync());
        _world.Install = swap;
        Assert.Equal(UpdateSupervisor.Done, await _world.RunAsync());
        Assert.Equal(Verdict("unchanged", "interrupted"), _world.Result);
        Assert.Equal(new UpdateInstaller.Result(Ux.V221, "interrupted", Begun: false), AsTheServiceReadsIt());
    }

    [Theory]
    [InlineData(10)]
    [InlineData(-1)]   // the clock was set back a little since
    public async Task Run_RequestYoungEnough_IsInstalled(double minutesAgo)
    {
        _world.Request(minutesAgo: minutesAgo);
        Assert.Equal(UpdateSupervisor.Done, await _world.RunAsync());
        Assert.Equal(UpdateRunWorld.New, _world.Exe);
    }

    [Theory]
    [InlineData("""{"version":"2.2.1","from":"2.2.0","port":0,"requestedAt":"2026-12-30T12:00:00Z"}""")]
    [InlineData("""{"version":"2.2.1","from":"2.2.0","port":65536,"requestedAt":"2026-12-30T12:00:00Z"}""")]
    [InlineData("""{"version":"2.2.1","from":"2.2.0","port":"18977","requestedAt":"2026-12-30T12:00:00Z"}""")]
    [InlineData("""{"version":"2.2.1","from":"2.2","port":18977,"requestedAt":"2026-12-30T12:00:00Z"}""")]
    [InlineData("""{"version":"2.2.1.0","from":"2.2.0","port":18977,"requestedAt":"2026-12-30T12:00:00Z"}""")]
    [InlineData("""{"version":"2.2.1","from":"2.2.0","port":18977}""")]
    [InlineData("""{"version":"2.2.1","from":"2.2""")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("")]
    public async Task Run_FileThatIsNoRequest_IsRemovedAndNothingInstalled(string text)
    {
        UpdateRunWorld.Write(_world.Paths.Request, text);
        Assert.Equal(UpdateSupervisor.Done, await _world.RunAsync());
        Assert.Equal(["--install --repair"], _world.Arguments);
        Assert.Equal((UpdateRunWorld.Old, true, null), (_world.Exe, _world.IsOver, _world.Result));
    }

    [Fact]
    public async Task Run_RequestForAnotherVersion_IsLeftAlone()
    {
        _world.Request("2.2.2");
        Assert.Equal(UpdateSupervisor.Done, await _world.RunAsync());
        Assert.Equal(["--install --repair"], _world.Arguments);
        Assert.Equal((true, null), (File.Exists(_world.Paths.Request), _world.Result));
    }

    [Fact]
    public async Task Run_RequestThatCannotBeReadNow_StaysForTheNextRun()
    {
        using (new FileStream(_world.Paths.Request, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(UpdateSupervisor.CouldNotRun, await _world.RunAsync());
        Assert.Empty(_world.Arguments);
        Assert.Equal((true, true), (File.Exists(_world.Paths.Request), _world.TaskThere));
    }

    [Fact]
    public async Task Run_NothingToRepair_TheTaskGoesWithoutAResult()
    {
        File.Delete(_world.Paths.Request);
        Assert.Equal(UpdateSupervisor.Done, await _world.RunAsync());
        Assert.Equal((true, null), (_world.IsOver, _world.Result));
    }

    // until a version that passed runs, the next run goes on
    [Theory]
    [InlineData("repair did not run")]
    [InlineData("main task disabled")]
    [InlineData("bin never passed")]
    [InlineData("no exe in bin")]
    public async Task Run_NoVersionThatPassedRuns_TheTaskStays(string what)
    {
        Answers(what is "repair did not run" ? InstallExit.CouldNotRun : InstallExit.FailedAfterSwap);
        switch (what)
        {
            case "repair did not run": File.Delete(_world.Paths.Request); break;
            case "main task disabled": _world.Tasks.SetEnabled(UpdateInstaller.MainTask, false); break;
            case "bin never passed": _world.Unverified = true; break;
            default: File.Delete(_world.Paths.Install.Exe); break;
        }
        Assert.Equal(UpdateSupervisor.NotYet, await _world.RunAsync());
        Assert.Equal((true, null), (_world.TaskThere, _world.Result));
    }

    // the verdict is saved before it is handed over: the run after a cut in between says the same
    [Fact]
    public async Task Run_CutAfterTheResult_RepeatsIt()
    {
        Answers(InstallExit.NoHealthAnswer);
        _world.OnStep = step => { if (step is "delete running.json") throw new IOException("cut"); };
        Assert.Equal(UpdateSupervisor.CouldNotRun, await _world.RunAsync());
        Assert.Equal(Verdict("rolled-back", "health"), _world.Result);
        _world.OnStep = null;
        Answers(InstallExit.Done);
        File.Delete(_world.Paths.Result);   // the service has read it
        Assert.Equal(UpdateSupervisor.Done, await _world.RunAsync());
        Assert.Equal((Verdict("rolled-back", "health"), true), (_world.Result, _world.IsOver));
    }

    [Fact]
    public async Task Run_Log_IsBegunAnewAndTakesNoMoreThanItsLimit()
    {
        UpdateRunWorld.Write(_world.Paths.Log, new string('o', UpdateSupervisor.MaxLog + 1));
        string line = new('f', 100_000);
        _world.Install = (_, say) =>
        {
            for (int i = 0; i < 30; i++) say(line);
            return Task.FromResult<int?>(InstallExit.Failed);
        };
        Assert.Equal(UpdateSupervisor.Done, await _world.RunAsync());
        Assert.DoesNotContain('o', _world.Log[..1000].Replace("over", "", StringComparison.Ordinal));
        Assert.InRange(_world.Log.Length, UpdateSupervisor.MaxLog - 2 * line.Length, UpdateSupervisor.MaxLog + 1000);
        Assert.Contains("unchanged 2.2.0 -> 2.2.1 installer-failed", _world.Log, StringComparison.Ordinal);   // its own lines are never left out
    }

    [Fact]
    public void Register_Request_RegistersAndStartsTheTask()
    {
        _world.Tasks.Delete(UpdateInstaller.TemporaryTask);
        Assert.Equal(UpdateSupervisor.Done, _world.Register());
        Assert.Equal(["register BluettiWatcherUpdate", "start BluettiWatcherUpdate"], _world.Tasks.Calls.TakeLast(2));
        string xml = _world.Tasks.Read(UpdateInstaller.TemporaryTask)!.Xml;
        Assert.Contains(@"\conhost.exe</Command>", xml, StringComparison.Ordinal);
        Assert.Contains($"<Arguments>--headless &quot;{_world.Paths.Exe}&quot; --update-run</Arguments>", xml, StringComparison.Ordinal);
        Assert.Contains($"<WorkingDirectory>{_data}</WorkingDirectory>", xml, StringComparison.Ordinal);
        foreach (string rule in new[] { "<LogonTrigger>", "<Interval>PT5M</Interval>", "<RunLevel>LeastPrivilege</RunLevel>", "<MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>",
            "<DisallowStartIfOnBatteries>false<", "<StopIfGoingOnBatteries>false<", "<StartWhenAvailable>true<", "<ExecutionTimeLimit>PT5M<" })
            Assert.Contains(rule, xml, StringComparison.Ordinal);
        Assert.True(File.Exists(_world.Paths.Request));   // the task takes it
    }

    [Theory]
    [InlineData("no request")]
    [InlineData("another version")]
    [InlineData("the scheduler refuses")]
    [InlineData("the task does not start")]   // its trigger would install what the service reports as refused
    public void Register_Refused_LeavesNoTask(string what)
    {
        _world.Tasks.Delete(UpdateInstaller.TemporaryTask);
        switch (what)
        {
            case "no request": File.Delete(_world.Paths.Request); break;
            case "another version": _world.Request("2.2.2"); break;
            default:
                string at = what is "the scheduler refuses" ? "register BluettiWatcherUpdate" : "start BluettiWatcherUpdate";
                _world.OnStep = step => { if (string.Equals(step, at, StringComparison.Ordinal)) throw new Win32Exception(5); };
                break;
        }
        Assert.Equal(UpdateSupervisor.NotYet, _world.Register());
        Assert.Null(_world.Tasks.Read(UpdateInstaller.TemporaryTask));
        Assert.Contains("REFUSED", _world.Said.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"D\update\2.2.1\pkg\bin\", "2.2.1")]
    [InlineData(@"D\bin", null)]
    [InlineData(@"D\update\2.2.1\other\bin", null)]
    [InlineData(@"D\update\2.2\pkg\bin", null)]
    [InlineData(@"D\update\2.2.1.0\pkg\bin", null)]
    [InlineData(@"E\update\2.2.1\pkg\bin", null)]   // another data directory
    [InlineData(@"C:\", null)]
    public void Find_OnlyTheReleasesPlaceUnderTheDataDirectory(string folder, string? version)
    {
        var found = UpdateRunPaths.Find(Path.Combine(@"C:\x", folder), new InstallPaths(@"C:\x\D"));
        Assert.Equal(version, found?.Version.ToString());
    }
}
