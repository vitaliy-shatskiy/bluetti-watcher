using System.Globalization;
using BluettiWatcher.Io;
using BluettiWatcher.Io.Ble;

namespace BluettiWatcher.Tests;

/// <summary>The restart backstop for a Bluetooth link Windows holds open while every open hangs (design.md §3 Bluetooth reader).</summary>
public sealed class BleHangWatchTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 14, 31, 0, TimeSpan.Zero);
    private readonly string _dir = Directory.CreateTempSubdirectory("bw-hang-").FullName;
    private readonly ManualClock _clock = new(T0);
    private readonly List<string> _log = [];
    private readonly CountingRestarter _restarter = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Marker => Path.Combine(_dir, BleHangWatch.MarkerFile);

    private BleHangWatch Watch(bool dryRun = false, string? marker = null) => new(marker ?? Marker, dryRun, _clock, _log.Add, _restarter);

    /// <summary>One hung poll at each given minute after T0, Windows reporting <paramref name="state"/> for the link.</summary>
    private async Task HungAt(BleHangWatch w, double[] minutes, string? state = "Connected")
    {
        foreach (var m in minutes)
        {
            _clock.Now = T0.AddMinutes(m);
            await w.HungAsync(_ => Task.FromResult(state), TestContext.Current.CancellationToken);
        }
    }

    private static double[] Minutes(int from, int to) => [.. Enumerable.Range(from, to - from + 1).Select(m => (double)m)];

    private Task WriteMarker(string text) => File.WriteAllTextAsync(Marker, text, TestContext.Current.CancellationToken);

    [Fact]
    public async Task HungAsync_HungUnderFiveMinutes_DoesNotRestart()
    {
        await HungAt(Watch(), Minutes(0, 4));
        Assert.Equal(0, _restarter.Restarts);
        Assert.Empty(_log);
    }

    [Fact]
    public async Task HungAsync_HungFiveMinutes_RestartsOnceNamingTheHeldLink()
    {
        await HungAt(Watch(), Minutes(0, 7));
        Assert.Equal(1, _restarter.Restarts);
        string line = Assert.Single(_log);
        Assert.Contains("every Bluetooth open hung for 5 min (6 polls); Windows reports the station Connected while no open completes", line, StringComparison.Ordinal);
        Assert.Contains("restarting: the logon task BluettiWatcher brings the service back within 5 min", line, StringComparison.Ordinal);
        Assert.Equal(T0.AddMinutes(5), DateTimeOffset.Parse(await File.ReadAllTextAsync(Marker, TestContext.Current.CancellationToken), CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task HungAsync_TwoHungPollsFiveMinutesApart_DoesNotRestart()
    {
        await HungAt(Watch(), [0, 6]);
        Assert.Equal(0, _restarter.Restarts);
    }

    [Fact]
    public async Task Ended_AReadingBetweenHungPolls_StartsTheRunOver()
    {
        var w = Watch();
        await HungAt(w, Minutes(0, 4));
        w.Ended();
        await HungAt(w, Minutes(5, 7));
        Assert.Equal(0, _restarter.Restarts);
    }

    [Theory]
    [InlineData("Disconnected")]
    [InlineData(null)]
    [InlineData("unknown (TimeoutException)")]
    public async Task HungAsync_WindowsDoesNotReportTheLinkConnected_NeverRestarts(string? state)
    {
        await HungAt(Watch(), Minutes(0, 40), state);
        Assert.Equal(0, _restarter.Restarts);
        Assert.Contains("not restarting", Assert.Single(_log), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HungAsync_RestartedUnderThirtyMinutesAgo_DoesNotRestartYet()
    {
        await WriteMarker(T0.AddMinutes(-20).ToString("O", CultureInfo.InvariantCulture));
        await HungAt(Watch(), Minutes(0, 9));
        Assert.Equal(0, _restarter.Restarts);
        Assert.Contains("not restarting: the last restart counted for this was at", Assert.Single(_log), StringComparison.Ordinal);
    }

    /// <summary>A restart that did not heal the link is tried again once the guard has passed, the run still hung.</summary>
    [Fact]
    public async Task HungAsync_StillHungPastTheGuard_RestartsAgain()
    {
        await WriteMarker(T0.ToString("O", CultureInfo.InvariantCulture));
        await HungAt(Watch(), Minutes(0, 31));
        Assert.Equal(1, _restarter.Restarts);
        Assert.Contains("restarting: the logon task BluettiWatcher brings the service back within 5 min", _log[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task HungAsync_RestartedOverThirtyMinutesAgo_Restarts()
    {
        await WriteMarker(T0.AddMinutes(-26).ToString("O", CultureInfo.InvariantCulture));
        await HungAt(Watch(), Minutes(0, 5));
        Assert.Equal(1, _restarter.Restarts);
    }

    /// <summary>A marker the service cannot read as a past time fails closed: a restart counted now, the guard from there.</summary>
    [Theory]
    [InlineData("garbage")]
    [InlineData("2026-12-04T15:31:00.0000000+00:00")]   // an hour ahead: the clock was set back
    public async Task HungAsync_CorruptOrFutureMarker_CountsAsARestartNow(string marker)
    {
        await WriteMarker(marker);
        var w = Watch();
        await HungAt(w, Minutes(0, 34));
        Assert.Equal(0, _restarter.Restarts);
        await HungAt(w, Minutes(35, 36));
        Assert.Equal(1, _restarter.Restarts);
    }

    [Fact]
    public async Task HungAsync_MarkerCannotBeWritten_LogsWhyAndDoesNotRestart()
    {
        await HungAt(Watch(marker: Directory.CreateDirectory(Path.Combine(_dir, "m")).FullName), Minutes(0, 40));
        Assert.Equal(0, _restarter.Restarts);
        Assert.Contains("could not be written", Assert.Single(_log), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HungAsync_DryRun_LogsOnceAndNeitherRestartsNorWrites()
    {
        await HungAt(Watch(dryRun: true), Minutes(0, 7));
        Assert.Equal(0, _restarter.Restarts);
        Assert.Contains("dry run, would restart the service process", Assert.Single(_log), StringComparison.Ordinal);
        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public async Task HungAsync_RestarterRefuses_LogsWhy()
    {
        _restarter.Refusal = "lockWaitSec is 0";
        await HungAt(Watch(), Minutes(0, 5));
        Assert.Equal(1, _restarter.Asked);
        Assert.Contains("not restarting: lockWaitSec is 0", Assert.Single(_log), StringComparison.Ordinal);
    }

    private sealed class CountingRestarter : IServiceRestarter
    {
        public string? Refusal { get; set; }
        public int Asked { get; private set; }
        public int Restarts { get; private set; }

        public string? Restart()
        {
            Asked++;
            if (Refusal is not null) return Refusal;
            Restarts++;
            return null;
        }
    }
}
