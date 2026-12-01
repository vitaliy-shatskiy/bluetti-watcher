using System.Net;
using System.Net.Sockets;
using BluettiWatcher.Http;
using BluettiWatcher.Modes;
using BluettiWatcher.PowerMode;
using static BluettiWatcher.Tests.Modes.ManualEcoWorld;

namespace BluettiWatcher.Tests.Modes;

/// <summary>The power-mode command while the service runs: it asks over the API (a real loopback port of the test's own) and writes nothing itself.</summary>
public sealed class ManualEcoServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The world's engine behind a published port; with <c>changeWait</c> zero every change answers 202.</summary>
    private sealed class Service : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly MiniHttpServer _http;
        private readonly Task _serving;
        private readonly PublishedService _published;

        public Service(ManualEcoWorld world, TimeSpan? changeWait = null)
        {
            var api = new ModesApi(world.Config, world.Engine, changeWait);
            _http = new MiniHttpServer(IPAddress.Loopback, 0, api.HandleAsync, world.Log.Add);
            _http.Start();
            world.Config.Port = _http.BoundPort;
            _serving = _http.RunAsync(_stop.Token);
            _published = new PublishedService(world.Config);
            Assert.Null(_published.Publish());
        }

        public async ValueTask DisposeAsync()
        {
            _published.Dispose();
            await _stop.CancelAsync();
            await _serving;
            _http.Dispose();
            _stop.Dispose();
        }
    }

    [Fact]
    public async Task Eco_ServiceRunning_SelectsItWithAnEndAndWritesNothingItself()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await using var service = new Service(w);

        var (code, output) = w.Switch("eco", "-For", "30");

        Assert.True(code == 0, output);
        Assert.Contains("(by the service)", output, StringComparison.Ordinal);
        Assert.True(w.Engine.Settings.Selection.TimedEco);
        Assert.Equal((Saver, CapWatts, "eco"), (w.Plan, w.Watts, w.Flag.Mode));
        Assert.False(w.Flag.Owes || w.EndTask);
        Assert.Equal(1, w.Switch("status").Code);
    }

    [Fact]
    public async Task Off_ServicesEco_ReleasedAndReturned()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await using var service = new Service(w);
        Assert.Equal(0, w.Switch("eco").Code);

        var (code, output) = w.Switch("off");

        Assert.Equal((0, "power mode: normal (by the service)"), (code, output.Trim()));
        Assert.Equal((Balanced, DefaultWatts, "normal"), (w.Plan, w.Watts, w.Flag.Mode));
    }

    [Fact]
    public async Task Off_InACutOverAManualEco_EcoStaysWithTheStation()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: false);
        await using var service = new Service(w);
        Assert.Equal(0, w.Switch("eco").Code);

        var (code, output) = w.Switch("off");

        Assert.Equal(0, code);
        Assert.Contains("your eco ended; the service keeps eco", output, StringComparison.Ordinal);
        Assert.Equal((Saver, "eco", "station"), (w.Plan, w.Flag.Mode, w.Flag.Source));
    }

    [Fact]
    public async Task Off_NothingOfTheUsersToEnd_SaysSoAndTouchesNothing()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: false);
        await using var service = new Service(w);

        var (code, output) = w.Switch("off");

        Assert.Equal(2, code);
        Assert.Contains("off: the service keeps eco", output, StringComparison.Ordinal);
        Assert.Equal((Saver, CapWatts, "eco"), (w.Plan, w.Watts, w.Flag.Mode));
    }

    [Fact]
    public async Task Off_EmergencySwitchedOnByHand_LiftsItAndEndsTheEco()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await using var service = new Service(w);
        Assert.Equal(0, w.Switch("eco").Code);
        Assert.Equal(0, w.Switch("on").Code);

        var (code, output) = w.Switch("off");

        Assert.True(code == 0, output);
        Assert.Equal((Balanced, DefaultWatts, "normal"), (w.Plan, w.Watts, w.Flag.Mode));
    }

    [Fact]
    public async Task Eco_EcoPickedOnThePage_KeptAndSaidSo()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await w.Engine.SelectAsync(BuiltInModes.Eco, Ct);
        await using var service = new Service(w);

        var (code, output) = w.Switch("eco", "-For", "30");

        Assert.Equal(0, code);
        Assert.Contains("picked on the page, it has no end", output, StringComparison.Ordinal);
        Assert.False(w.Engine.Settings.Selection.TimedEco);
    }

    [Fact]
    public async Task Eco_Emergency_RefusedAsWithoutTheService()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await using var service = new Service(w);
        Assert.Equal(0, w.Switch("on").Code);

        var (code, output) = w.Switch("eco");

        Assert.Equal(2, code);
        Assert.Contains("emergency is stricter", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Eco_AcceptedAndStillRunning_IsNotReportedAsDone()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        w.Broker.Hold = release.Task;
        await using var service = new Service(w, changeWait: TimeSpan.Zero);
        w.Env["POWER_MODE_SERVICE_WAIT_MS"] = "0";

        var (code, output) = w.Switch("eco");
        release.SetResult();
        await w.Engine.Pending;

        Assert.Equal(2, code);
        Assert.Contains("COULD NOT CONFIRM", output, StringComparison.Ordinal);
        Assert.Equal("eco", w.Flag.Mode);
    }

    [Fact]
    public async Task Eco_AcceptedAndSlow_WaitedForThenReported()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await using var service = new Service(w, changeWait: TimeSpan.Zero);

        var (code, output) = w.Switch("eco");

        Assert.True(code == 0, output);
        Assert.Equal("eco", w.Flag.Mode);
    }

    [Fact]
    public async Task Eco_AnActionFails_NoteNamesIt()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        w.Broker.Refuses = true;
        await using var service = new Service(w);

        var (code, output) = w.Switch("eco");

        Assert.Equal(0, code);
        Assert.Contains("note: gpu.powerLimit failed", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task End_Due_ServiceEndsIt()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await using var service = new Service(w);
        Assert.Equal(0, w.Switch("eco", "-For", "30").Code);

        var (code, output) = w.Switch("end", "-TaskUntil", w.Flag.Until);

        Assert.Equal((0, "power mode: normal (eco ended)"), (code, output.Trim()));
        Assert.Equal((Balanced, DefaultWatts), (w.Plan, w.Watts));
    }

    [Fact]
    public async Task End_NotDue_EcoRunsOn()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await using var service = new Service(w);
        Assert.Equal(0, w.Switch("eco", "-For", "30").Code);

        var (code, output) = w.Switch("end");

        Assert.Equal(0, code);
        Assert.Contains("not due, eco runs on", output, StringComparison.Ordinal);
        Assert.Equal("eco", w.Flag.Mode);
    }

    [Fact]
    public async Task Eco_ServiceStopped_DirectAsBefore()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await using (new Service(w)) { }

        var (code, output) = w.Switch("eco", "-For", "30");

        Assert.True(code == 0, output);
        Assert.True(w.Flag.Owes && w.EndTask);
    }

    [Fact]
    public async Task Eco_ServiceDiedWithoutASign_DirectAsBefore()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        w.Config.Port = ClosedPort();
        using var published = new PublishedService(w.Config);
        Assert.Null(published.Publish());

        var (code, output) = w.Switch("eco", "-For", "30");

        Assert.True(code == 0, output);
        Assert.True(w.Flag.Owes && w.EndTask);
    }

    [Fact]
    public async Task Eco_ServiceOfAnotherFlag_DirectAsBefore()
    {
        using var w = new ManualEcoWorld();
        using var other = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await using var service = new Service(other);
        w.Config.Port = other.Config.Port;
        using var published = new PublishedService(w.Config);
        Assert.Null(published.Publish());

        var (code, output) = w.Switch("eco", "-For", "30");

        Assert.True(code == 0, output);
        Assert.True(w.Flag.Owes);
        Assert.Equal("", other.FlagText);
    }

    [Fact]
    public async Task Eco_ConnectionDropped_NeitherDoneNorWrittenBesideTheService()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        string before = w.FlagText;
        await using var dropping = new DroppingPort();
        w.Config.Port = dropping.Port;
        using var published = new PublishedService(w.Config);
        Assert.Null(published.Publish());

        var (code, output) = w.Switch("eco", "-For", "30");

        Assert.Equal((2, before), (code, w.FlagText));
        Assert.Contains("COULD NOT CONFIRM", output, StringComparison.Ordinal);
    }

    /// <summary>A port that accepts a connection and resets it: asked, never answered.</summary>
    private sealed class DroppingPort : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task _dropping;

        public DroppingPort()
        {
            _listener.Start();
            _dropping = DropAllAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        private async Task DropAllAsync()
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    client.LingerState = new LingerOption(true, 0);
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { Assert.NotNull(e); }   // the port was stopped
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            await _dropping;
            _listener.Dispose();
        }
    }

    private static int ClosedPort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }
}
