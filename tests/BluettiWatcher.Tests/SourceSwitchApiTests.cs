using System.Text;
using System.Text.Json;
using BluettiWatcher.Decision;
using BluettiWatcher.Http;
using BluettiWatcher.Io;
using BluettiWatcher.Io.Ble;
using BluettiWatcher.Storage;
using static BluettiWatcher.Tests.Fx;

namespace BluettiWatcher.Tests;

/// <summary>
/// A service with the two real source modules over fake readers, the switch API and the wake keeper on a fake task: the
/// world the switch and no-station tests drive (design.md §4 Reading sources, No station).
/// </summary>
internal sealed class SourcesWorld : IDisposable
{
    public const int Port = 18940;

    /// <param name="seed">Writes the store before the service loads it.</param>
    /// <param name="scanConnector">The Bluetooth connector of <see cref="BleReader"/> and the setup scan.</param>
    /// <param name="config">Changes the config (station, type) before anything reads it.</param>
    /// <param name="cloudReader">The real cloud reader the setup's station change resets.</param>
    public SourcesWorld(Action<StationStore>? seed = null, IBleConnector? scanConnector = null, Action<StationConfig>? config = null, Func<StationConfig, BluettiCloudReader>? cloudReader = null)
    {
        Directory.CreateDirectory(Dir);
        Config = new StationConfig { DataDir = Dir, Mac = "AA:BB:CC:DD:EE:FF", PollSec = 60, ReaderTimeoutSec = 10 };
        config?.Invoke(Config);
        File.WriteAllText(Config.CloudTokenFile, "{}");   // signed in: the cloud module has no problem
        Store = new StationStore(Path.Combine(Dir, "station.db"));
        seed?.Invoke(Store);
        Wake = new WakeKeeper(Config, new FakeWakeTask(WakeCalls), Store, Log);
        Sources = SourceModule.List(Config, Bluetooth, Cloud, static () => new CloudStatus("ok", "signed in", null));
        Service = new StationService(Config, new FallbackReader(Sources, log: Log), Actions, Hibernator, new FixedFlag(FlagView.Normal), Store, Clock, Log, Wake);
        var connector = scanConnector ?? new ScanConnector();
        BleReader = new NativeBleReader(Config, connector, Log, TimeSpan.FromMilliseconds(300), time: Clock);
        Scan = new StationScan(connector, BleReader, Clock, Log);
        CloudReader = cloudReader?.Invoke(Config);
        Api = new StationApi(Config, Service, Store, Clock, T0, setup: new SetupApi(Config, Service, Sources, Log, Scan, Store, BleReader, CloudReader));
    }

    public BluettiCloudReader? CloudReader { get; }
    public NativeBleReader BleReader { get; }
    public StationScan Scan { get; }

    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "bluetti-sources-test-" + Guid.NewGuid().ToString("N"));
    public StationConfig Config { get; }
    public ManualClock Clock { get; } = new(T0);
    public QueueReader Bluetooth { get; } = new();
    public QueueReader Cloud { get; } = new();
    public FakeActions Actions { get; } = new();
    public FakeHibernator Hibernator { get; } = new(true);
    public List<string> WakeCalls { get; } = [];
    public List<string> Lines { get; } = [];
    public StationStore Store { get; }
    public WakeKeeper Wake { get; }
    public IReadOnlyList<SourceModule> Sources { get; }
    public StationService Service { get; }
    public StationApi Api { get; }

    public void Log(string line) { lock (Lines) Lines.Add(line); }

    public static HttpRequest Req(string method, string path, string body = "", bool guarded = true)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Host"] = $"127.0.0.1:{Port}" };
        if (guarded) headers["X-Station"] = "1";
        return new HttpRequest(method, path, new Dictionary<string, string>(), headers, Encoding.UTF8.GetBytes(body));
    }

    public async Task<(int Status, JsonElement Body)> SendAsync(HttpRequest r)
    {
        var resp = await Api.HandleAsync(r, CancellationToken.None);
        string text = Encoding.UTF8.GetString(resp.Body);
        return (resp.Status, resp.ContentType.StartsWith("application/json", StringComparison.Ordinal) && text.Length > 0 ? JsonElement.Parse(text) : default);
    }

    public Task<(int Status, JsonElement Body)> SwitchAsync(string id, bool on, bool guarded = true) =>
        SendAsync(Req("PUT", $"/api/reading-sources/{id}", on ? """{"enabled":true}""" : """{"enabled":false}""", guarded));

    public async Task<JsonElement> HealthAsync() => (await SendAsync(Req("GET", "/api/health"))).Body;

    public void Dispose()
    {
        CloudReader?.Dispose();
        Service.Dispose();
        Store.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(Dir, recursive: true);
    }
}

/// <summary>design.md §4 Reading sources: one switch per source, saved, applied at the next poll, an older reading dropped.</summary>
public sealed class SourceSwitchApiTests
{
    /// <summary>Calls <paramref name="during"/> while the station is read: a switch saved while a poll is in flight.</summary>
    private sealed class DuringReader(Func<Task> during, Reading answer) : IStationReader
    {
        public async Task<Reading?> ReadAsync(CancellationToken ct)
        {
            await during();
            return answer;
        }
    }

    [Fact]
    public async Task A_switch_is_saved_applied_at_the_next_poll_and_an_older_reading_is_dropped()
    {
        using var w = new SourcesWorld();
        var ct = TestContext.Current.CancellationToken;
        w.Bluetooth.Default = Bat(60);
        w.Cloud.Default = Bat(61);
        await w.Service.PollAsync(ct);
        Assert.Equal("bluetooth", w.Service.LastAccepted?.Source);

        // Saved: the answer lists the switches, the file holds them; nothing restarted.
        var (status, list) = await w.SwitchAsync("bluetooth", false);
        Assert.Equal(200, status);
        Assert.Equal([("bluetooth", false), ("cloud", true)], list.EnumerateArray().Select(s => (s.GetProperty("id").GetString(), s.GetProperty("enabled").GetBoolean())).ToArray());
        Assert.Equal(["cloud"], ReadingSourceFile.ReadChoice(w.Dir, w.Log).Enabled);
        var get = (await w.SendAsync(SourcesWorld.Req("GET", "/api/reading-sources"))).Body;
        Assert.Equal(list.GetRawText(), get.GetRawText());

        // Applied at the next poll: Bluetooth is not opened, the cloud answers.
        w.Clock.Now = T0.AddMinutes(1);
        await w.Service.PollAsync(ct);
        Assert.Equal((1, 1), (w.Bluetooth.Reads, w.Cloud.Reads));
        Assert.Equal("cloud", w.Service.LastAccepted?.Source);
        Assert.Equal("cloud", (await w.HealthAsync()).GetProperty("lastSource").GetString());

        // A reading of a poll that started before a switch change: dropped, no row, no miss.
        var (rawBefore, _) = w.Store.Counts();
        var acceptedAt = w.Service.LastAcceptedAt;
        using var during = new StationService(w.Config, new DuringReader(async () => await w.SwitchAsync("bluetooth", true), Bat(10)), w.Actions, w.Hibernator,
            new FixedFlag(FlagView.Normal), w.Store, w.Clock, w.Log);
        w.Clock.Now = T0.AddMinutes(2);
        await during.PollAsync(ct);
        var (rawAfter, _) = w.Store.Counts();
        Assert.Equal(rawBefore, rawAfter);
        Assert.Null(during.LastAccepted);
        Assert.Equal(0, during.State.Misses);
        Assert.Equal(acceptedAt, w.Service.LastAcceptedAt);
        Assert.Contains(w.Lines, l => l.StartsWith("reading dropped", StringComparison.Ordinal));
        Assert.Equal(["bluetooth", "cloud"], ReadingSourceFile.ReadChoice(w.Dir, w.Log).Enabled);
    }

    [Fact]
    public async Task A_switch_saved_while_the_poll_waits_behind_a_mode_change_drops_its_reading()
    {
        using var w = new SourcesWorld();
        var ct = TestContext.Current.CancellationToken;
        w.Bluetooth.Default = Bat(60);
        var (rawBefore, _) = w.Store.Counts();

        // A mode change holds the gate; the poll has read and waits behind it; then a switch is saved.
        w.Actions.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True((await w.Service.SetModeAsync(ManualMode.Eco, ct)).Ok);
        var applying = w.Service.ApplyPendingAsync(ct);
        var poll = w.Service.PollAsync(ct);
        Assert.Equal(1, w.Bluetooth.Reads);
        Assert.False(poll.IsCompleted);
        Assert.Equal(200, (await w.SwitchAsync("bluetooth", false)).Status);
        w.Actions.Hold.SetResult();
        await applying;
        await poll;

        var (rawAfter, _) = w.Store.Counts();
        Assert.Equal(rawBefore, rawAfter);   // no row of the old choice
        Assert.Null(w.Service.LastAccepted);
        Assert.Contains(w.Lines, l => l.StartsWith("reading dropped", StringComparison.Ordinal));
    }
}
