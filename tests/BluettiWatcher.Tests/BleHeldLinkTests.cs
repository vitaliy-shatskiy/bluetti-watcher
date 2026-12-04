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
        Assert.Contains("this process holds no reference to it", Assert.Single(_log), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HungAsync_StillConnectedWhileThisProcessHoldsObjects_SaysHowMany()
    {
        await Hung(new BleHeldLink(_log.Add), 2, live: 2);
        Assert.Contains("this process still holds 2 Bluetooth object(s)", Assert.Single(_log), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Disconnected")]
    [InlineData(null)]
    public async Task HungAsync_NotConnected_SaysNothing(string? state)
    {
        await Hung(new BleHeldLink(_log.Add), 5, state);
        Assert.Empty(_log);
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
