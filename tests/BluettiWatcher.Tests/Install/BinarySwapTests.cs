using BluettiWatcher.Install;
using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>The swap rules: the folders and the file locks are real, the scheduler and the processes are in memory.</summary>
public sealed class BinarySwapTests : IDisposable
{
    private readonly InstallWorld _world = new();
    private readonly List<string> _log = [];
    private FileStream? _held;

    private InstallPaths Paths => _world.Paths;
    private string Log => string.Join('\n', _log);

    public void Dispose()
    {
        LetGo();
        _world.Dispose();
    }

    private void LetGo() => _held?.Dispose();

    /// <summary>bin holds v1, bin.new v2, bin.old v0 when asked for.</summary>
    private void Given(bool bin = true, bool staging = true, bool previous = false, bool unverified = false, bool? task = true)
    {
        if (bin) InstallWorld.Put(Paths.Bin, 1, unverified);
        if (staging) InstallWorld.Put(Paths.Staging, 2);
        if (previous) InstallWorld.Put(Paths.Previous, 0);
        if (task is { } enabled) _world.PutTask(enabled);
    }

    private BinarySwap NewSwap() => new(Paths, InstallWorld.Task, _world.Seams, _log.Add);

    private void Register() => _world.Tasks.Register(InstallWorld.Task, "<Task/>", InstallWorld.AccessList);

    private Task<SwapFailure?> SwapAsync(Action? register = null) =>
        NewSwap().InstallAsync(register ?? Register, () => _world.Seams.Answers(InstallWorld.Port));

    private void Refuse(params string[] steps) => _world.Before = step =>
    {
        if (steps.Contains(step)) throw new IOException($"refused: {step}");
    };

    private void ServiceNeverEnds()
    {
        _world.Processes.Running.Add(new FolderProcess(1, Paths.ServiceExe));
        _world.Processes.Immortal.Add(1);
    }

    private static FileStream Hold(string file, FileShare share = FileShare.Read) => new(file, FileMode.Open, FileAccess.Read, share);

    // ---- a swap that works

    [Fact]
    public async Task Upgrade_ServiceEndsAfterTwoLooks_NewVersionLiveAndPassed()
    {
        Given();
        ServiceNeverEnds();
        _world.Before = step => { if (step == "list" && _world.Trace.Count(s => s == "list") == 2) _world.Processes.Running.Clear(); };
        Assert.Null(await SwapAsync());
        Assert.Equal("disable|stop|kill|enable|register|start|health", _world.ServiceSteps);
        Assert.Equal(3, _world.Trace.Count(s => s == "list"));
        Assert.Equal(("v2", "bin", ScheduledTaskState.Running), (InstallWorld.In(Paths.Bin), _world.Folders, _world.TaskState));
        Assert.False(File.Exists(Paths.DisabledTaskMarker));
    }

    [Fact]
    public async Task Upgrade_Order_FilesAndMarkerOnDiskBeforeTheTaskIsTouched()
    {
        Given();
        string seen = "";
        _world.Healthy = () =>
        {
            seen = $"{InstallWorld.In(Paths.Previous)}/{InstallWorld.In(Paths.Bin)}";
            return true;
        };
        bool markerAtStop = false;
        _world.Before = step => { if (step == "stop") markerAtStop = File.Exists(Paths.DisabledTaskMarker); };
        Assert.Null(await SwapAsync());
        Assert.Equal(["write .unverified", "flush bin.new", "write installer-disabled-task", "disable", "stop"], _world.Trace.Take(5));
        Assert.True(markerAtStop);
        Assert.Equal("v1/v2 unverified", seen);   // the previous version is kept until the new one answered
        Assert.Contains("the last version that passed the health check waits", Log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FirstInstall_NoTaskNoBin_RegisterStartHealthOnly()
    {
        Given(bin: false, task: null);
        Assert.Null(await SwapAsync());
        Assert.Equal("register|start|health", _world.ServiceSteps);
        Assert.Equal(("v2", "bin", ScheduledTaskState.Running), (InstallWorld.In(Paths.Bin), _world.Folders, _world.TaskState));
    }

    [Fact]
    public async Task TaskFoundDisabled_GoodRun_RegisteredEnabled()
    {
        Given(task: false);
        Assert.Null(await SwapAsync());
        Assert.Equal("stop|kill|register|start|health", _world.ServiceSteps);
        Assert.Equal(("v2", ScheduledTaskState.Running), (InstallWorld.In(Paths.Bin), _world.TaskState));
    }

    [Fact]
    public async Task BinNeverPassed_GoodRun_OnlyTheNewVersionStays()
    {
        Given(previous: true, unverified: true);
        Assert.Null(await SwapAsync());
        Assert.Equal(("v2", "bin"), (InstallWorld.In(Paths.Bin), _world.Folders));
    }

    [Fact]
    public async Task UnverifiedPrevious_Log_NotCalledTheLastThatPassed()
    {
        Given(unverified: true);
        Assert.Null(await SwapAsync());
        Assert.Contains("it never passed the health check either", Log, StringComparison.Ordinal);
        Assert.DoesNotContain("last version that passed", Log, StringComparison.Ordinal);
    }

    // an antivirus that reads the new files for some seconds
    [Fact]
    public async Task StagingHeldForSomeSeconds_RenameRetried()
    {
        Given();
        int refused = 0;
        _world.Before = step => { if (step == "move bin.new bin" && refused < 20) { refused++; throw new IOException("held"); } };
        Assert.Null(await SwapAsync());
        Assert.Equal((20, "v2"), (refused, InstallWorld.In(Paths.Bin)));
    }

    [Fact]
    public async Task MarkerCannotBeRemoved_SwapCompletes_NextRunRemovesIt()
    {
        Given();
        _world.Before = step => { if (step == "stop") _held = Hold(Paths.DisabledTaskMarker); };
        Assert.Null(await SwapAsync());
        Assert.Equal(("v2", ScheduledTaskState.Running), (InstallWorld.In(Paths.Bin), _world.TaskState));
        Assert.Single(_log, l => l.Contains("its marker", StringComparison.Ordinal) && l.Contains("was not removed", StringComparison.Ordinal));
        Assert.True(File.Exists(Paths.DisabledTaskMarker));
        LetGo();
        _world.Before = null;
        Assert.True(await NewSwap().RepairAsync());
        Assert.Equal((false, ScheduledTaskState.Running), (File.Exists(Paths.DisabledTaskMarker), _world.TaskState));
    }

    [Fact]
    public async Task PassedButCannotBeMarked_PreviousKept()
    {
        Given();
        Refuse("delete .unverified");
        Assert.Null(await SwapAsync());
        Assert.Equal(("v2 unverified", "v1"), (InstallWorld.In(Paths.Bin), InstallWorld.In(Paths.Previous)));
        Assert.Contains("could not be marked as passed", Log, StringComparison.Ordinal);
    }

    // ---- a failure before the swap

    [Fact]
    public async Task NoStagedExe_RefusedBeforeTheTaskIsTouched()
    {
        Given(staging: false);
        var failure = await SwapAsync();
        Assert.Equal(SwapFault.BeforeSwap, failure?.Fault);
        Assert.Contains("nothing was changed", failure?.Text, StringComparison.Ordinal);
        Assert.Empty(_world.Trace);
    }

    [Fact]
    public async Task ServiceNeverEnds_NothingSwapped_TaskStartedAgain()
    {
        Given();
        ServiceNeverEnds();
        var failure = await SwapAsync();
        Assert.Equal(new SwapFailure(SwapFault.BeforeSwap, InstallProblem.FileHeld("BluettiWatcherService (pid 1)"),
            $"{Paths.Bin} is still in use after 30 s (running: BluettiWatcherService (pid 1)); nothing was swapped, the previous version stays; the task 'BluettiWatcher' is enabled and started"), failure);
        Assert.Equal(("v1", "v2 unverified", "bin,bin.new"), (InstallWorld.In(Paths.Bin), InstallWorld.In(Paths.Staging), _world.Folders));
        Assert.Equal("disable|stop|kill|enable|start", _world.ServiceSteps);
    }

    [Fact]
    public async Task ExeHeldOpen_NamedAndNothingSwapped()
    {
        Given();
        using var held = Hold(Paths.Exe);
        Assert.Contains("held open: BluettiWatcher.exe", (await SwapAsync())?.Text, StringComparison.Ordinal);
        Assert.Equal(("v1", ScheduledTaskState.Running), (InstallWorld.In(Paths.Bin), _world.TaskState));
    }

    [Fact]
    public async Task StagingHeldForGood_PreviousIsBinAgain_NothingRegistered()
    {
        Given();
        using var held = Hold(Path.Combine(Paths.Staging, InstallPaths.ServiceExeName), FileShare.None);
        var failure = await SwapAsync();
        Assert.Equal(SwapFault.BeforeSwap, failure?.Fault);
        Assert.Contains("could not be moved", failure?.Text, StringComparison.Ordinal);
        Assert.Contains("nothing was swapped", failure?.Text, StringComparison.Ordinal);
        Assert.Equal(InstallProblem.FileHeld(InstallPaths.ServiceExeName), failure?.Problem);
        Assert.Equal(("v1", "bin,bin.new"), (InstallWorld.In(Paths.Bin), _world.Folders));
        Assert.Equal("disable|stop|kill|enable|start", _world.ServiceSteps);
    }

    [Fact]
    public async Task StopFails_TaskNotLeftDisabled()
    {
        Given();
        Refuse("stop");
        Assert.Contains("refused: stop", (await SwapAsync())?.Text, StringComparison.Ordinal);
        Assert.Equal(("disable|enable|start", "v1"), (_world.ServiceSteps, InstallWorld.In(Paths.Bin)));
    }

    [Fact]
    public async Task StartFailsAfterAFailure_EnabledAndSaid()
    {
        Given();
        Refuse("stop", "start");
        Assert.Contains("could not be started (refused: start)", (await SwapAsync())?.Text, StringComparison.Ordinal);
        Assert.Equal(ScheduledTaskState.Ready, _world.TaskState);
    }

    [Fact]
    public async Task EnableFailsOnce_RetriedOnTheWayOutAndStarted()
    {
        Given();
        bool refused = false;
        _world.Before = step =>
        {
            if (step == "stop") throw new IOException("no");
            if (step == "enable" && !refused) { refused = true; throw new IOException("busy"); }
        };
        Assert.Contains("could not be started (busy)", (await SwapAsync())?.Text, StringComparison.Ordinal);
        Assert.Equal((ScheduledTaskState.Running, false), (_world.TaskState, File.Exists(Paths.DisabledTaskMarker)));
    }

    [Fact]
    public async Task EnableAlwaysFails_MarkerStays_NextRunHeals()
    {
        Given();
        Refuse("stop", "enable");
        await SwapAsync();
        Assert.Equal((ScheduledTaskState.Disabled, true), (_world.TaskState, File.Exists(Paths.DisabledTaskMarker)));
        Assert.Contains(NewSwap().Pending(), l => l.Contains("left the task 'BluettiWatcher' disabled", StringComparison.Ordinal));
        _world.Before = null;
        Assert.True(await NewSwap().RepairAsync());
        Assert.Equal((ScheduledTaskState.Running, false), (_world.TaskState, File.Exists(Paths.DisabledTaskMarker)));
        Assert.Empty(NewSwap().Pending());
    }

    [Fact]
    public async Task UserDisabledTask_FailureBeforeTheSwap_StaysDisabled()
    {
        Given(task: false);
        ServiceNeverEnds();
        Assert.Contains("nothing was swapped", (await SwapAsync())?.Text, StringComparison.Ordinal);
        Assert.Equal(("stop|kill", ScheduledTaskState.Disabled), (_world.ServiceSteps, _world.TaskState));
    }

    [Fact]
    public async Task UserDisabledTask_RegistrationFails_PreviousBackAndStaysDisabled()
    {
        Given(task: false);
        Refuse("register");
        Assert.Equal(SwapFault.AfterSwap, (await SwapAsync())?.Fault);
        Assert.Equal(("v1", ScheduledTaskState.Disabled), (InstallWorld.In(Paths.Bin), _world.TaskState));
    }

    [Fact]
    public async Task FirstInstall_SwapFails_ClaimsNoPreviousVersion()
    {
        Given(bin: false, task: null);
        Refuse("move bin.new bin");
        string? text = (await SwapAsync())?.Text;
        Assert.EndsWith("nothing was installed", text, StringComparison.Ordinal);
    }

    // ---- two faults: the message says what is on the disk

    [Fact]
    public async Task NeitherFolderWillMove_SaysNoProgram_NextRunRepairs()
    {
        Given();
        Refuse("move bin.new bin", "move bin.old bin");
        string? text = (await SwapAsync())?.Text;
        Assert.Contains($"NO program is in {Paths.Bin}", text, StringComparison.Ordinal);
        Assert.Contains($"rename {Paths.Previous} to bin", text, StringComparison.Ordinal);
        Assert.EndsWith("is enabled and has nothing to run until then", text, StringComparison.Ordinal);
        Assert.DoesNotContain("the previous version stays", text, StringComparison.Ordinal);
        Assert.Equal((ScheduledTaskState.Ready, false), (_world.TaskState, File.Exists(Paths.DisabledTaskMarker)));
        _world.Before = null;
        Assert.True(await NewSwap().RepairAsync());
        Assert.Equal(("v1", "bin,bin.new"), (InstallWorld.In(Paths.Bin), _world.Folders));
    }

    [Fact]
    public async Task WayBackCutTwice_SaysNoProgram_NextRunRepairsAndClears()
    {
        Given();
        _world.Healthy = () => false;
        Refuse("move bin.old bin", "move bin.failed bin");
        string? text = (await SwapAsync())?.Text;
        Assert.Contains("the way back failed too", text, StringComparison.Ordinal);
        Assert.Contains("NO program is in", text, StringComparison.Ordinal);
        Assert.Equal("enable", _world.ServiceSteps.Split('|')[^1]);
        _world.Before = null;
        Assert.True(await NewSwap().RepairAsync());
        Assert.Equal(("v1", "bin"), (InstallWorld.In(Paths.Bin), _world.Folders));
    }

    [Fact]
    public async Task WayBackRefusedOnce_NewVersionStaysAndRuns()
    {
        Given();
        _world.Healthy = () => false;
        Refuse("move bin bin.failed");
        Assert.Contains("the new version stays", (await SwapAsync())?.Text, StringComparison.Ordinal);
        Assert.Equal(("v2 unverified", "v1", ScheduledTaskState.Running), (InstallWorld.In(Paths.Bin), InstallWorld.In(Paths.Previous), _world.TaskState));
    }

    // ---- a failure after the swap

    [Fact]
    public async Task NoHealthAnswer_PreviousBackAndStarted()
    {
        Given();
        _world.Healthy = () => false;
        Assert.Equal(new SwapFailure(SwapFault.NoHealthAnswer, InstallProblem.NoAnswer, "the new version did not answer the health check; the previous version is back; the task 'BluettiWatcher' is enabled and started"), await SwapAsync());
        Assert.Equal(("v1", "bin", ScheduledTaskState.Running), (InstallWorld.In(Paths.Bin), _world.Folders, _world.TaskState));
        Assert.Equal("disable|stop|kill|enable|register|start|health|disable|stop|kill|enable|start", _world.ServiceSteps);
    }

    [Fact]
    public async Task MarkerHeldOnTheWayBack_PreviousStartedAndSaid()
    {
        Given();
        _world.Healthy = () => false;
        InstallWorld.Write(Paths.DisabledTaskMarker, "x");
        using var held = Hold(Paths.DisabledTaskMarker, FileShare.ReadWrite);
        Assert.EndsWith("is enabled and started", (await SwapAsync())?.Text, StringComparison.Ordinal);
        Assert.Equal(("v1", ScheduledTaskState.Running), (InstallWorld.In(Paths.Bin), _world.TaskState));
    }

    [Fact]
    public async Task NewVersionWillNotEnd_PreviousKept_NextFailureEndsOnTheOneThatPassed()
    {
        Given();
        _world.Healthy = () =>
        {
            ServiceNeverEnds();
            return false;
        };
        Assert.Contains("the way back failed too", (await SwapAsync())?.Text, StringComparison.Ordinal);
        Assert.Equal(("v2 unverified", "v1", "start"), (InstallWorld.In(Paths.Bin), InstallWorld.In(Paths.Previous), _world.ServiceSteps.Split('|')[^1]));

        _world.Processes.Running.Clear();
        _world.Healthy = () => false;
        InstallWorld.Put(Paths.Staging, 3);
        await SwapAsync();
        Assert.Equal(("v1", "bin", ScheduledTaskState.Running), (InstallWorld.In(Paths.Bin), _world.Folders, _world.TaskState));
    }

    // one call the scheduler's service does not answer
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task NoHealthAnswer_AReadOfTheTaskFails_PreviousBackAllTheSame(int failing)
    {
        Given();
        int reads = 0;
        _world.Healthy = () =>
        {
            _world.Tasks.OnRead = () => { if (++reads == failing) throw new System.ComponentModel.Win32Exception(1722); };
            return false;
        };
        Assert.Equal(InstallProblem.NoAnswer, (await SwapAsync())?.Problem);
        Assert.Equal(("v1", "bin", ScheduledTaskState.Running), (InstallWorld.In(Paths.Bin), _world.Folders, _world.TaskState));
        Assert.True(reads >= failing);
    }

    [Fact]
    public async Task FirstInstall_NoHealthAnswer_RemovedAgain()
    {
        Given(bin: false, task: null);
        _world.Healthy = () => false;
        Assert.Equal(new SwapFailure(SwapFault.NoHealthAnswer, InstallProblem.NoAnswerRemoved, "the new version did not answer the health check; it was removed again, nothing is installed"), await SwapAsync());
        Assert.Equal(("", null), (_world.Folders, _world.TaskState));
    }

    [Theory]
    [InlineData(true, "disable|stop|kill|enable|disable|stop|kill|enable|start")]
    [InlineData(null, "kill|kill")]   // no task before: nothing to start
    public async Task RegistrationFails_PreviousBack(bool? task, string steps)
    {
        Given(task: task);
        Refuse("register");
        var failure = await SwapAsync();
        Assert.Equal(SwapFault.AfterSwap, failure?.Fault);
        Assert.Contains("refused: register", failure?.Text, StringComparison.Ordinal);
        Assert.Equal(("v1", "bin", steps), (InstallWorld.In(Paths.Bin), _world.Folders, _world.ServiceSteps));
    }

    [Theory]
    [InlineData(false, "v1", "v1/v2 unverified")]   // bin passed: it is the version to go back to, not an old leftover
    [InlineData(true, "v0", "v0/v2 unverified")]    // bin never passed: bin.old is not given up for it
    public async Task NoHealthAnswer_OldPreviousThere_EndsOnTheLastThatPassed(bool unverified, string ends, string during)
    {
        Given(previous: true, unverified: unverified);
        string seen = "";
        _world.Healthy = () =>
        {
            seen = $"{InstallWorld.In(Paths.Previous)}/{InstallWorld.In(Paths.Bin)}";
            return false;
        };
        await SwapAsync();
        Assert.Equal((during, ends, "bin"), (seen, InstallWorld.In(Paths.Bin), _world.Folders));
    }

    // ---- what an interrupted run left

    [Theory]
    [InlineData(false, true, false, true, "v0", "")]                              // cut between the two renames
    [InlineData(true, true, false, false, "v1", "")]                              // bin passed: left alone
    [InlineData(false, false, false, false, "", "")]                              // a first installation
    [InlineData(true, true, true, true, "v0", "disable|stop|kill|enable|start")]  // cut in the health check
    [InlineData(true, false, true, false, "v1 unverified", "")]                   // nothing to go back to
    public async Task Repair_Folders(bool bin, bool previous, bool unverified, bool did, string ends, string steps)
    {
        Given(bin, staging: false, previous, unverified);
        Assert.Equal((did, ends, steps), (await NewSwap().RepairAsync(), InstallWorld.In(Paths.Bin), _world.ServiceSteps));
    }

    [Fact]
    public async Task Repair_UnverifiedBinInUse_NotMovedAndTaskEnabledAgain()
    {
        Given(previous: true, unverified: true);
        ServiceNeverEnds();
        var e = await Assert.ThrowsAsync<InstallProblemException>(NewSwap().RepairAsync);
        Assert.Contains("still in use", e.Message, StringComparison.Ordinal);
        Assert.Equal(("v1 unverified", "v0", ScheduledTaskState.Running), (InstallWorld.In(Paths.Bin), InstallWorld.In(Paths.Previous), _world.TaskState));
    }

    [Fact]
    public async Task Repair_TaskDisabledByTheUser_StaysDisabled()
    {
        Given(task: false);
        Assert.False(await NewSwap().RepairAsync());
        Assert.Equal((ScheduledTaskState.Disabled, 0), (_world.TaskState, _world.Trace.Count));
    }

    [Theory]
    [InlineData(null, true, "")]                 // no task left: the marker alone goes
    [InlineData(false, false, "enable")]         // no exe to start: not called started
    [InlineData(false, true, "enable|start")]
    public async Task Repair_Marker(bool? task, bool bin, string steps)
    {
        Given(bin: bin, staging: false, task: task);
        InstallWorld.Write(Paths.DisabledTaskMarker, "x");
        Assert.True(await NewSwap().RepairAsync());
        Assert.Equal((steps, false), (_world.ServiceSteps, File.Exists(Paths.DisabledTaskMarker)));
        Assert.Equal(steps == "enable|start", Log.Contains("enabled and started", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, true, true, "never passed the health check: the last version that passed")]
    [InlineData(false, true, false, "left no ")]
    [InlineData(true, false, true, null)]
    public void Pending_NamesWhatIsLeft_ChangesNothing(bool bin, bool previous, bool unverified, string? says)
    {
        Given(bin: bin, previous: previous, unverified: unverified);
        string before = _world.Everything;
        string pending = string.Join('\n', NewSwap().Pending());
        if (says is null) Assert.Empty(pending);
        else Assert.Contains(says, pending, StringComparison.Ordinal);
        Assert.Equal(before, _world.Everything);
    }

    [Fact]
    public void Pending_PreviousNeverPassedEither_SaidSo()
    {
        Given(unverified: true);
        InstallWorld.Put(Paths.Previous, 0, unverified: true);
        Assert.Contains("it never passed the health check either", string.Join('\n', NewSwap().Pending()), StringComparison.Ordinal);
    }
}
