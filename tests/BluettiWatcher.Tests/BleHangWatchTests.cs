using System.Globalization;
using BluettiWatcher.Io.Ble;

namespace BluettiWatcher.Tests;

/// <summary>The restart backstop for a Bluetooth link Windows holds open while every open hangs (design.md §3 Bluetooth reader).</summary>
public sealed class BleHangWatchTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 14, 31, 0, TimeSpan.Zero);
    private readonly string _dir = Directory.CreateTempSubdirectory("bw-hang-").FullName;
    private readonly ManualClock _clock = new(T0);
    private readonly List<string> _log = [];
    private int _restarts;
    private string? _refuse;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Marker => Path.Combine(_dir, BleHangWatch.MarkerFile);

    private BleHangWatch Watch(bool dryRun = false) => new(Marker, dryRun, _clock, _log.Add, () =>
    {
        if (_refuse is not null) return _refuse;
        _restarts++;
        return null;
    });

    /// <summary>One hung poll at each given minute after T0.</summary>
    private async Task HungAt(BleHangWatch w, params double[] minutes)
    {
        foreach (var m in minutes)
        {
            _clock.Now = T0.AddMinutes(m);
            await w.HungAsync(() => Task.FromResult<string?>("Connected"));
        }
    }

    [Fact]
    public async Task HungAsync_HungUnderFiveMinutes_DoesNotRestart()
    {
        await HungAt(Watch(), 0, 1, 2, 3, 4);
        Assert.Equal(0, _restarts);
        Assert.Empty(_log);
    }

    [Fact]
    public async Task HungAsync_HungFiveMinutes_RestartsOnceNamingTheHeldLink()
    {
        var w = Watch();
        await HungAt(w, 0, 1, 2, 3, 4, 5, 6, 7);
        Assert.Equal(1, _restarts);
        string line = Assert.Single(_log);
        Assert.Contains("every Bluetooth open hung for 5 min (6 polls); Windows reports the station Connected while no open completes", line, StringComparison.Ordinal);
        Assert.Contains("restarting the service process", line, StringComparison.Ordinal);
        Assert.Equal(T0.AddMinutes(5), DateTimeOffset.Parse(await File.ReadAllTextAsync(Marker, TestContext.Current.CancellationToken), CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task HungAsync_TwoHungPollsFiveMinutesApart_DoesNotRestart()
    {
        await HungAt(Watch(), 0, 6);
        Assert.Equal(0, _restarts);
    }

    [Fact]
    public async Task Ended_AReadingBetweenHungPolls_StartsTheRunOver()
    {
        var w = Watch();
        await HungAt(w, 0, 1, 2, 3, 4);
        w.Ended();
        await HungAt(w, 5, 6, 7);
        Assert.Equal(0, _restarts);
    }

    [Fact]
    public async Task HungAsync_RestartedUnderThirtyMinutesAgo_DoesNotRestartAgain()
    {
        await File.WriteAllTextAsync(Marker, T0.AddMinutes(-20).ToString("O", CultureInfo.InvariantCulture), TestContext.Current.CancellationToken);
        var w = Watch();
        await HungAt(w, 0, 1, 2, 3, 4, 5, 6);
        Assert.Equal(0, _restarts);
        Assert.Contains("not restarting: the service restarted for this at", Assert.Single(_log), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HungAsync_RestartedOverThirtyMinutesAgo_Restarts()
    {
        await File.WriteAllTextAsync(Marker, T0.AddMinutes(-26).ToString("O", CultureInfo.InvariantCulture), TestContext.Current.CancellationToken);
        await HungAt(Watch(), 0, 1, 2, 3, 4, 5);
        Assert.Equal(1, _restarts);
    }

    [Fact]
    public async Task HungAsync_DryRun_LogsOnceAndNeitherRestartsNorWrites()
    {
        await HungAt(Watch(dryRun: true), 0, 1, 2, 3, 4, 5, 6, 7);
        Assert.Equal(0, _restarts);
        Assert.Contains("dry run, would restart the service process", Assert.Single(_log), StringComparison.Ordinal);
        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public async Task HungAsync_RestartRefused_LogsWhy()
    {
        _refuse = "lockWaitSec is 0";
        await HungAt(Watch(), 0, 1, 2, 3, 4, 5);
        Assert.Contains("not restarting: lockWaitSec is 0", Assert.Single(_log), StringComparison.Ordinal);
    }
}
