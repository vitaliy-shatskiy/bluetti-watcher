using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using BluettiWatcher.Http;
using BluettiWatcher.Modes;
using BluettiWatcher.PowerMode;
using BluettiWatcher.Tests.PowerModeScript;
using static BluettiWatcher.Tests.Modes.ManualEcoWorld;

namespace BluettiWatcher.Tests.Modes;

/// <summary>The power-mode command while the service runs: it asks over the API (a real loopback port of the test's own) and writes nothing itself.</summary>
[Trait("Category", "Integration")]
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

    /// <summary>
    /// The installed service names its flag in config.json only: the command line a user's shell starts (no POWER_MODE_FILE)
    /// finds the service beside that flag and asks it, never writing a second flag of its own.
    /// </summary>
    [Fact]
    public async Task Eco_FlagNamedOnlyInConfigJson_CommandLineGoesThroughTheService()
    {
        using var w = new ManualEcoWorld(start: DateTimeOffset.UtcNow);
        await w.StepAsync(mains: true);
        await using var service = new Service(w);
        var env = UserShell(w);

        var r = await Pm.SpawnCliAsync(["eco", "-For", "30"], env);

        Assert.True(r.Status == 0, r.Out + r.Err);
        Assert.Contains("(by the service)", r.Out, StringComparison.Ordinal);
        Assert.True(w.Engine.Settings.Selection.TimedEco);
        Assert.False(w.Flag.Owes || w.EndTask);
        Assert.False(File.Exists(Path.Combine(env["ProgramData"], "BluettiWatcher", "power-mode.json")), "a second flag beside the service's");
    }

    /// <summary>The flag folder grants an extra reader read, and config.json names it (an install's extraReaders): the command still has the service confirm its eco.</summary>
    [Fact]
    public async Task Eco_FolderGrantsTheConfiguredReader_ConfirmedByTheService()
    {
        using var w = new ManualEcoWorld(start: DateTimeOffset.UtcNow);
        await GrantTheReaderAsync(w, mains: true);
        await using var service = new Service(w);

        var r = await Pm.SpawnCliAsync(["eco", "-For", "30"], UserShell(w));

        Assert.True(r.Status == 0, r.Out + r.Err);
        Assert.Contains("(by the service)", r.Out, StringComparison.Ordinal);
        Assert.True(w.Engine.Settings.Selection.TimedEco);
    }

    /// <summary>`off` after an eco the service holds for the user: through the service, the plan returned, exit 0.</summary>
    [Fact]
    public async Task Off_EcoTheServiceHolds_ReleasedThroughTheService()
    {
        using var w = new ManualEcoWorld(start: DateTimeOffset.UtcNow);
        await GrantTheReaderAsync(w, mains: true);
        await using var service = new Service(w);
        var env = UserShell(w);
        Assert.Equal(0, (await Pm.SpawnCliAsync(["eco", "-For", "30"], env)).Status);

        var r = await Pm.SpawnCliAsync(["off"], env);

        Assert.True(r.Status == 0, r.Out + r.Err);
        Assert.Equal("power mode: normal (by the service)", r.Out.Trim());
        Assert.Equal((Balanced, "normal", false), (w.Plan, w.Flag.Mode, w.EndTask));
    }

    /// <summary>`off` in a cut after the user's eco: the user's end is gone, the service keeps eco for the station, exit 0.</summary>
    [Fact]
    public async Task Off_InACutAfterTheUsersEco_EcoStaysWithTheStation()
    {
        using var w = new ManualEcoWorld(start: DateTimeOffset.UtcNow);
        await GrantTheReaderAsync(w, mains: false);
        await using var service = new Service(w);
        var env = UserShell(w);
        Assert.Equal(0, (await Pm.SpawnCliAsync(["eco", "-For", "30"], env)).Status);

        var r = await Pm.SpawnCliAsync(["off"], env);

        Assert.True(r.Status == 0, r.Out + r.Err);
        Assert.Contains("your eco ended; the service keeps eco", r.Out, StringComparison.Ordinal);
        Assert.Equal((Saver, "eco", "station"), (w.Plan, w.Flag.Mode, w.Flag.Source));
    }

    /// <summary>
    /// The world as an install with an extra reader: the service's names carry it, one poll runs, and the flag folder then
    /// grants the reader read (Users stands in for the account), as the owner's does.
    /// </summary>
    private static async Task GrantTheReaderAsync(ManualEcoWorld w, bool mains)
    {
        w.Config.PowerMode.ExtraReaders = ["Users"];
        w.Env["POWER_MODE_EXTRA_READERS"] = "Users";
        await w.StepAsync(mains);
        string folder = w.MakeFlagFolder();   // on mains the poll writes no flag, so no folder
        var r = await Pm.SpawnAsync("pwsh", ["-NoProfile", "-NonInteractive", "-Command", $"$ErrorActionPreference = 'Stop'; {Pm.AclPs}Set-TestAcl $env:FLAG_DIR 'Modify' @('S-1-5-32-545=ReadAndExecute')"], Pm.Merge(Pm.BaseEnv(), Pm.Env(("FLAG_DIR", folder))));
        Assert.True(r.Status == 0, r.Out + r.Err);
    }

    /// <summary>
    /// The exe's environment as a user's shell has it: the world's tools but none of the four POWER_MODE_* names, and a
    /// %LOCALAPPDATA% of the test's own whose config.json names them all (the flag, mutex, task prefix and extra readers);
    /// %ProgramData% too, so a direct write never reaches the PC's.
    /// </summary>
    private static Dictionary<string, string> UserShell(ManualEcoWorld w)
    {
        string root = Path.GetDirectoryName(w.Config.DataDir) ?? "";
        string localAppData = Path.Combine(root, "localappdata");
        Directory.CreateDirectory(Path.Combine(localAppData, "bluetti-watcher"));
        var names = w.Config.PowerMode;
        File.WriteAllText(Path.Combine(localAppData, "bluetti-watcher", "config.json"),
            JsonSerializer.Serialize(new { powerMode = new { flagPath = w.Config.FlagFile, mutex = names.Mutex, taskPrefix = names.TaskPrefix, extraReaders = names.ExtraReaders } }));
        var env = Pm.Merge(Pm.BaseEnv(), w.Env);
        foreach (string name in Pm.NameVarList) env.Remove(name);
        env["LOCALAPPDATA"] = localAppData;
        env["ProgramData"] = Directory.CreateDirectory(Path.Combine(root, "programdata")).FullName;
        return env;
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

    [Fact]
    public async Task Eco_PortOfADeadServiceTakenByAnotherProgram_DirectAsBefore()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        using var stranger = new MiniHttpServer(IPAddress.Loopback, 0, (_, _) => Task.FromResult(HttpResponse.Forbidden("not yours")), _ => { });
        stranger.Start();
        using var stop = new CancellationTokenSource();
        var serving = stranger.RunAsync(stop.Token);
        // The service that published this port died with the file in place; its pid is another process's by now (the start differs).
        w.MakeFlagFolder();
        await File.WriteAllTextAsync(ServiceFile(w), $$"""{ "port": {{stranger.BoundPort}}, "pid": {{Environment.ProcessId}}, "started": "2001-01-01T00:00:00.0000000Z" }""", Ct);

        var (code, output) = w.Switch("eco", "-For", "30");

        await stop.CancelAsync();
        await serving;
        Assert.True(code == 0, output);
        Assert.True(w.Flag.Owes && w.EndTask);
    }

    [Theory]
    [InlineData("\"pid\": 2147483644, \"started\": \"2001-01-01T00:00:00.0000000Z\" }")]
    [InlineData("\"pid\": 0 }")]
    [InlineData("\"pi")]
    public async Task Eco_FileOfAServiceThatIsGone_DirectAsBefore(string left)
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await using var dropping = new DroppingPort();   // asking it would end in COULD NOT CONFIRM
        w.MakeFlagFolder();
        await File.WriteAllTextAsync(ServiceFile(w), $"{{ \"port\": {dropping.Port}, {left}", Ct);

        var (code, output) = w.Switch("eco", "-For", "30");

        Assert.True(code == 0, output);
        Assert.True(w.Flag.Owes && w.EndTask);
    }

    [Fact]
    public async Task Eco_RunByTheServicesOwnModeAction_RefusedAtOnce()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await using var service = new Service(w);
        w.Env[PowerModeSwitch.ServiceChildVariable] = "1";

        var (code, output) = w.Switch("eco", "-For", "30");

        Assert.Equal(2, code);
        Assert.Contains("a program the service started", output, StringComparison.Ordinal);
        Assert.False(w.Engine.Settings.Selection.TimedEco);
    }

    [Fact]
    public async Task Run_AProgramTheServiceStarts_IsMarked()
    {
        var r = await new BluettiWatcher.Io.ProcessRunner().RunAsync("cmd.exe", ["/c", "echo", $"[%{PowerModeSwitch.ServiceChildVariable}%]"], TimeSpan.FromSeconds(10), Ct);

        Assert.Equal("[1]", r.Lines[0].Trim());
    }

    [Fact]
    public async Task Status_ServicesEcoServiceGone_SaysItIsNotRunning()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await using (new Service(w))
        {
            Assert.Equal(0, w.Switch("eco").Code);
            Assert.Contains("applied by the service, which returns", w.Switch("status").Out, StringComparison.Ordinal);
        }

        var (code, output) = w.Switch("status");

        Assert.Equal(1, code);
        Assert.Contains("service not running: it returns the plan and the GPU limit when it starts", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Off_ServicesEcoServiceGone_SaysWhoReturnsTheGpuLimit()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await using (new Service(w)) Assert.Equal(0, w.Switch("eco").Code);

        var (code, output) = w.Switch("off");

        Assert.Equal((0, CapWatts), (code, w.Watts));
        Assert.Contains("service not running: it returns the GPU limit when it starts", output, StringComparison.Ordinal);
        Assert.DoesNotContain("recorded no power limit", output, StringComparison.Ordinal);
        w.Restart();
        await w.StepAsync(mains: true);
        Assert.Equal((Balanced, DefaultWatts), (w.Plan, w.Watts));
    }

    private static string ServiceFile(ManualEcoWorld w) => Path.Combine(Path.GetDirectoryName(w.Config.FlagFile) ?? "", PowerModeSwitch.ServiceFileName);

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
            catch (Exception e) when (e is SocketException or InvalidOperationException) { Assert.NotNull(e); }   // the port was stopped, during an accept or between two (InvalidOperationException, the base of ObjectDisposedException)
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
