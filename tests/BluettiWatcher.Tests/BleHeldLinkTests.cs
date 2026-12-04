using BluettiWatcher.Io.Ble;

namespace BluettiWatcher.Tests;

/// <summary>The one line that names who holds the station's link once this process has closed everything of it.</summary>
public class BleHeldLinkTests
{
    private readonly List<string> _log = [];

    private static async Task Hung(BleHeldLink held, int polls, string? state = "Connected", int live = 0)
    {
        for (int i = 0; i < polls; i++) await held.HungAsync(_ => Task.FromResult(state), () => live, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task HungAsync_OneHungPoll_SaysNothing()
    {
        await Hung(new BleHeldLink(_log.Add), 1);
        Assert.Empty(_log);
    }

    [Fact]
    public async Task HungAsync_StillConnectedAndNothingHeld_NamesAnotherHolderOnce()
    {
        await Hung(new BleHeldLink(_log.Add), 5);
        Assert.Contains("this process holds no device or service object of the station", Assert.Single(_log), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HungAsync_StillConnectedWhileThisProcessHoldsObjects_SaysHowMany()
    {
        await Hung(new BleHeldLink(_log.Add), 2, live: 2);
        Assert.Contains("this process still holds 2 device or service object(s)", Assert.Single(_log), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Disconnected")]
    [InlineData(null)]
    public async Task HungAsync_NotConnected_SaysNothing(string? state)
    {
        await Hung(new BleHeldLink(_log.Add), 5, state);
        Assert.Empty(_log);
    }

    /// <summary>Whatever Windows answers, a run of hung polls asks it once: no hung poll starts a device lookup of its own.</summary>
    [Theory]
    [InlineData("Disconnected")]
    [InlineData(null)]
    [InlineData("Connected")]
    public async Task HungAsync_ManyHungPolls_ProbesOncePerRun(string? state)
    {
        var held = new BleHeldLink(_log.Add);
        int probes = 0;
        for (int i = 0; i < 5; i++)
            await held.HungAsync(_ => { probes++; return Task.FromResult(state); }, () => 0, TestContext.Current.CancellationToken);
        Assert.Equal(1, probes);
    }

    /// <summary>A probe that hung or threw is said once per run: the state is unknown, never silence.</summary>
    [Fact]
    public async Task HungAsync_StateUnknown_SaysSoOnce()
    {
        await Hung(new BleHeldLink(_log.Add), 5, "unknown (TimeoutException)");
        Assert.Contains("Windows did not say the station's link state: unknown (TimeoutException)", Assert.Single(_log), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ended_BetweenHungPolls_StartsTheRunOver()
    {
        var held = new BleHeldLink(_log.Add);
        await Hung(held, 1);
        held.Ended();
        await Hung(held, 1);
        Assert.Empty(_log);
    }
}
