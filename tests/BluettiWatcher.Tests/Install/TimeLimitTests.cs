using BluettiWatcher.Install;
using BluettiWatcher.Update;

namespace BluettiWatcher.Tests.Install;

/// <summary>A setup command that does not end: what it says, and that the next run puts right what it left.</summary>
public sealed class TimeLimitTests
{
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("disable")]
    [InlineData("stop")]
    [InlineData("register")]
    [InlineData("start")]
    public async Task Install_ASchedulerCallHangsForGood_TimedOutAndTheNextRunRepairs(string call)
    {
        using var world = InstallWorld.Upgrade();
        using var answer = new ManualResetEventSlim();
        var hangs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.Before = step =>
        {
            if (step != call || hangs.Task.IsCompleted) return;
            hangs.SetResult();
            answer.Wait(HangGuard, Ct);
        };
        var clock = new TimerClock(DateTimeOffset.UnixEpoch);
        var limit = new InstallOptions(InstallMode.Unattended).Limit;
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var command = TimeLimit.RunAsync(RunAsync, limit, clock, world.Error);
        await hangs.Task.WaitAsync(HangGuard, Ct);
        var (due, fire) = await clock.Created.WaitAsync(HangGuard, Ct);
        fire();
        Assert.Equal((InstallExit.Failed, limit), (await command.WaitAsync(HangGuard, Ct), due));
        Assert.Equal("[timed-out] It did not end within 3.5 minutes and was stopped. The next run puts right what it left", world.LastError);
        // the process ends here, and its lock with it
        using (var next = InstallWorld.From(world.TakeImage(call)))
            Assert.Equal((InstallExit.Done, "v2", ""), (await next.RunAsync(), InstallWorld.In(next.Paths.Bin), next.Error.ToString()));
        answer.Set();
        await ended.Task.WaitAsync(HangGuard, Ct);

        async Task<int> RunAsync()
        {
            try { return await world.RunAsync(new InstallOptions(InstallMode.Unattended)); }
            finally { ended.SetResult(); }
        }
    }

    [Fact]
    public async Task Command_ThatEndsOrFails_IsItsOwnAnswer()
    {
        using var said = new StringWriter();
        Assert.Equal(5, await TimeLimit.RunAsync(() => Task.FromResult(5), HangGuard, TimeProvider.System, said));
        await Assert.ThrowsAsync<TimeoutException>(() => TimeLimit.RunAsync(() => throw new TimeoutException("its own"), HangGuard, TimeProvider.System, said));
        Assert.Equal("", said.ToString());
    }

    [Theory]
    [InlineData(nameof(InstallMode.Attended), 4)]
    [InlineData(nameof(InstallMode.Unattended), 3.5)]
    [InlineData(nameof(InstallMode.Repair), 3.5)]
    public void Limit_StartedByTheUpdate_BelowTheUpdatesOwn(string mode, double minutes)
    {
        var limit = new InstallOptions(Enum.Parse<InstallMode>(mode)).Limit;
        Assert.Equal(TimeSpan.FromMinutes(minutes), limit);
        Assert.Equal(mode is nameof(InstallMode.Attended), limit >= UpdateRunPorts.InstallLimit);
    }
}
