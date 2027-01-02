using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Io;

/// <summary>
/// The task in the Task Scheduler: its trigger time and its enabled flag. The task's security, which the installer sets, lets
/// the user change it without elevation. A task that does not wake the computer is refused, never armed. Dry run: logged,
/// nothing is called.
/// </summary>
/// <remarks>
/// A scheduler call is synchronous and cannot be cancelled, so each command runs on a thread of its own and the answer is
/// waited for only so long. A command given up makes no further change once its call returns, and the next one starts only
/// after it: an arm that hung never turns the wake on behind a later disarm.
/// </remarks>
internal sealed class ScheduledWakeTask(StationConfig config, IScheduledTasks tasks, Action<string> log, TimeProvider? time = null) : IWakeTask
{
    /// <summary>The arm runs right before a hibernation and holds it for at most this long.</summary>
    public static readonly TimeSpan ArmTimeout = TimeSpan.FromSeconds(15);

    private const int TimedOutExit = -1;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private Task _last = Task.CompletedTask;

    private TimeSpan CommandTimeout => TimeSpan.FromSeconds(config.PowerModeTimeoutSec);
    private TimeSpan BeforeHibernateTimeout => ArmTimeout < CommandTimeout ? ArmTimeout : CommandTimeout;

    public Task<WakeTaskResult> ArmAsync(DateTimeOffset at, CancellationToken ct) =>
        RunAsync($"arm {at:O}", givenUp => Arm(at, givenUp), BeforeHibernateTimeout, ct);

    public Task<WakeTaskResult> DisarmAsync(CancellationToken ct, bool beforeHibernate = false) =>
        RunAsync("disarm", Disarm, beforeHibernate ? BeforeHibernateTimeout : CommandTimeout, ct);

    private WakeTaskResult Arm(DateTimeOffset at, CancellationToken givenUp)
    {
        string name = config.WakeTaskName;
        if (tasks.Read(name) is not { } task) return new WakeTaskResult(false, $"there is no task '{name}': install Bluetti Watcher again");
        if (!WakeTask.WakesTheComputer(task.Xml)) return new WakeTaskResult(false, "the task does not wake the computer: install Bluetti Watcher again");
        givenUp.ThrowIfCancellationRequested();
        tasks.SetTriggerTime(name, at);
        givenUp.ThrowIfCancellationRequested();
        tasks.SetEnabled(name, true);
        var armed = tasks.Read(name);
        var set = armed is null ? null : WakeTask.TimeOf(armed.Xml);
        string state = $"{armed?.State} {set:yyyy-MM-dd'T'HH:mm:sszzz}";
        // The instant, not its text: the scheduler writes it in an offset of its own. It keeps whole seconds.
        bool right = armed is { Enabled: true } && set is { } s && (s - at).Duration() < TimeSpan.FromSeconds(1);
        return right ? new WakeTaskResult(true, $"armed {state}") : new WakeTaskResult(false, $"the task did not take the wake time (read back: {state})");
    }

    private WakeTaskResult Disarm(CancellationToken givenUp)
    {
        string name = config.WakeTaskName;
        if (tasks.Read(name) is not { } task) return new WakeTaskResult(true, "not registered: nothing to turn off");
        givenUp.ThrowIfCancellationRequested();
        if (task.Enabled) tasks.SetEnabled(name, false);
        var left = tasks.Read(name);
        return left is { Enabled: true } ? new WakeTaskResult(false, "the task is still on") : new WakeTaskResult(true, $"disarmed {left?.State ?? ScheduledTaskState.Disabled}");
    }

    private async Task<WakeTaskResult> RunAsync(string what, Func<CancellationToken, WakeTaskResult> command, TimeSpan timeout, CancellationToken ct)
    {
        if (config.DryRun)
        {
            log($"dry run, would {what} the wake task {config.WakeTaskName}");
            return new WakeTaskResult(true, "dry run");
        }
        using var givenUp = CancellationTokenSource.CreateLinkedTokenSource(ct);
        WakeTaskResult result;
        int exit;
        try
        {
            result = await Start(command, givenUp.Token).WaitAsync(timeout, _time, ct);
            exit = result.Ok ? 0 : 1;
        }
        catch (TimeoutException) { (result, exit) = (new WakeTaskResult(false, "timed out"), TimedOutExit); }
        finally { await givenUp.CancelAsync(); }
        log($"wake task {what} -> exit {exit}: {result.Detail}");
        return result;
    }

    private Task<WakeTaskResult> Start(Func<CancellationToken, WakeTaskResult> command, CancellationToken givenUp)
    {
        lock (_gate)
        {
            var started = AfterAsync(_last, command, givenUp);
            _last = started;
            return started;
        }
    }

    private async Task<WakeTaskResult> AfterAsync(Task previous, Func<CancellationToken, WakeTaskResult> command, CancellationToken givenUp)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return await Task.Factory.StartNew(() =>
        {
            givenUp.ThrowIfCancellationRequested();
            try { return command(givenUp); }
            catch (Exception e) when (e is not OperationCanceledException) { return new WakeTaskResult(false, TaskAccess.Why(e, config.WakeTaskName)); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }
}
