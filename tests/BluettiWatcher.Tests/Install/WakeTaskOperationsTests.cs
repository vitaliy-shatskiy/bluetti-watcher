using System.ComponentModel;
using System.Globalization;
using BluettiWatcher.Install.Windows;
using BluettiWatcher.Io;

namespace BluettiWatcher.Tests.Install;

/// <summary>What the service does with the wake task (design.md §8 Wake during a cut, h): armed, read back and turned off.</summary>
public sealed class WakeTaskOperationsTests
{
    private const string Name = "BluettiWatcherWake";
    private const string Sid = "S-1-5-21-1-2-3-1001";
    private static readonly DateTimeOffset At = Time("2026-10-08T01:30:00+03:00");
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(5);

    private readonly WakeTaskScheduler _tasks = new();
    private readonly List<string> _log = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Time(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);

    private ScheduledWakeTask Wake(StationConfig? config = null, TimeProvider? time = null) => new(config ?? new StationConfig(), _tasks, _log.Add, time);

    private void Register()
    {
        Assert.Null(WakeTask.Register(_tasks, Name, Sid));
        _tasks.Inner.Calls.Clear();
    }

    [Fact]
    public async Task Arm_and_disarm_set_the_time_turn_the_task_on_and_off_and_say_so_in_the_log()
    {
        Register();
        var wake = Wake();
        Assert.Equal(new WakeTaskResult(true, "armed Ready 2026-10-08T01:30:00+03:00"), await wake.ArmAsync(At, Ct));
        Assert.True(_tasks.Read(Name)?.Enabled);
        Assert.Equal(new WakeTaskResult(true, "disarmed Disabled"), await wake.DisarmAsync(Ct));
        Assert.Equal(["time BluettiWatcherWake 2026-10-08T01:30:00.0000000+03:00", "enable BluettiWatcherWake", "disable BluettiWatcherWake"], _tasks.Inner.Calls);
        Assert.Equal(["wake task arm 2026-10-08T01:30:00.0000000+03:00 -> exit 0: armed Ready 2026-10-08T01:30:00+03:00", "wake task disarm -> exit 0: disarmed Disabled"], _log);
    }

    [Theory]
    [InlineData("2027-03-28T04:30:00+03:00", 2, 0, true)]      // the clock changed between the arm and the read: another text, the same instant
    [InlineData("2026-10-08T01:30:00.9+03:00", 3, 0, true)]    // the scheduler keeps whole seconds
    [InlineData("2027-03-28T04:30:00+03:00", 3, 60, false)]
    public async Task An_arm_is_good_when_the_task_reads_back_at_the_same_instant(string at, int offsetHours, int wrongMinutes, bool ok)
    {
        Register();
        (_tasks.Offset, _tasks.Error) = (TimeSpan.FromHours(offsetHours), TimeSpan.FromMinutes(wrongMinutes));
        Assert.Equal(ok, (await Wake().ArmAsync(Time(at), Ct)).Ok);
    }

    [Fact]
    public async Task A_task_that_does_not_wake_the_computer_is_never_armed()
    {
        _tasks.Inner.Put(Name, new ScheduledTaskInfo(WakeTask.Xml(Sid).Replace("<WakeToRun>true", "<WakeToRun>false", StringComparison.Ordinal), "D:", ScheduledTaskState.Disabled, Enabled: false));
        Assert.Equal(new WakeTaskResult(false, "the task does not wake the computer: install Bluetti Watcher again"), await Wake().ArmAsync(At, Ct));
        Assert.Empty(_tasks.Inner.Calls);
    }

    [Fact]
    public async Task Without_the_task_an_arm_fails_and_a_disarm_has_nothing_to_do()
    {
        Assert.Equal(new WakeTaskResult(false, "there is no task 'BluettiWatcherWake': install Bluetti Watcher again"), await Wake().ArmAsync(At, Ct));
        Assert.Equal(new WakeTaskResult(true, "not registered: nothing to turn off"), await Wake().DisarmAsync(Ct));
    }

    [Theory]
    [InlineData(5, "refused: the task was created with administrator rights. Delete 'BluettiWatcherWake' in Windows' Task Scheduler, opened as administrator, then install Bluetti Watcher again")]
    [InlineData(1722, "refused")]   // the scheduler's service is stopped
    public async Task A_refused_call_fails_with_its_reason(int error, string detail)
    {
        Register();
        _tasks.Inner.Before = _ => throw new Win32Exception(error, "refused");
        Assert.Equal(new WakeTaskResult(false, detail), await Wake().ArmAsync(At, Ct));
    }

    [Fact]
    public async Task A_dry_run_calls_nothing()
    {
        _tasks.OnRead = () => throw new InvalidOperationException("a dry run asked the scheduler");
        Assert.Equal(new WakeTaskResult(true, "dry run"), await Wake(new StationConfig { DryRun = true }).ArmAsync(At, Ct));
        Assert.Equal(["dry run, would arm 2026-10-08T01:30:00.0000000+03:00 the wake task BluettiWatcherWake"], _log);
    }

    [Theory]
    [InlineData("arm", 60, 15)]
    [InlineData("arm", 5, 5)]
    [InlineData("disarm", 60, 60)]
    [InlineData("disarm before hibernate", 60, 15)]
    public async Task A_scheduler_that_does_not_answer_is_given_up_in_time(string command, int configuredSec, int limitSec)
    {
        using var answer = new ManualResetEventSlim();
        _tasks.OnRead = () => answer.Wait(HangGuard, Ct);
        var clock = new TimerClock(At);
        var wake = Wake(new StationConfig { PowerModeTimeoutSec = configuredSec }, clock);
        var asked = command is "arm" ? wake.ArmAsync(At, Ct) : wake.DisarmAsync(Ct, beforeHibernate: command is not "disarm");
        var (due, fire) = await clock.Created.WaitAsync(HangGuard, Ct);
        Assert.Equal(TimeSpan.FromSeconds(limitSec), due);
        fire();
        Assert.Equal(new WakeTaskResult(false, "timed out"), await asked.WaitAsync(HangGuard, Ct));
        Assert.EndsWith(" -> exit -1: timed out", Assert.Single(_log), StringComparison.Ordinal);
        // the hung call ends before the test drops its gate
        _tasks.OnRead = null;
        answer.Set();
        await wake.DisarmAsync(Ct).WaitAsync(HangGuard, Ct);
    }

    // given up in its last call, the arm still turns the wake on once that returns: only a disarm that waited for it ends with it off
    [Theory]
    [InlineData("time", "time")]
    [InlineData("enable", "time,enable,disable")]
    public async Task An_arm_given_up_never_turns_the_wake_on_behind_a_later_disarm(string hangsIn, string calls)
    {
        Register();
        using var answer = new ManualResetEventSlim();
        var hangs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tasks.Inner.Before = call =>
        {
            if (!call.StartsWith(hangsIn, StringComparison.Ordinal)) return;
            hangs.SetResult();
            answer.Wait(HangGuard, Ct);
        };
        var clock = new TimerClock(At);
        var wake = Wake(time: clock);
        var arm = wake.ArmAsync(At, Ct);
        await hangs.Task.WaitAsync(HangGuard, Ct);
        (await clock.Created.WaitAsync(HangGuard, Ct)).Fire();
        Assert.False((await arm.WaitAsync(HangGuard, Ct)).Ok);

        var disarm = wake.DisarmAsync(Ct);
        Assert.False(disarm.IsCompleted);   // it waits for the call that hangs
        answer.Set();
        Assert.True((await disarm.WaitAsync(HangGuard, Ct)).Ok);
        Assert.False(_tasks.Read(Name)!.Enabled);   // registered above
        Assert.Equal(calls, string.Join(',', _tasks.Inner.Calls.Select(c => c.Split(' ')[0])));
    }
}
