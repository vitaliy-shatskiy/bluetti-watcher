using System.Text.Json;
using BluettiWatcher.Io.Ble;
using static BluettiWatcher.Tests.Fx;

namespace BluettiWatcher.Tests;

/// <summary>
/// A connector whose scan hears <see cref="Heard"/> and names <see cref="Radio"/>, or throws <see cref="Throw"/>; a scan
/// waits for <see cref="Gate"/> when one is set. Its open waits for <see cref="OpenGate"/> (a Bluetooth read in flight).
/// </summary>
internal sealed class ScanConnector : IBleConnector
{
    public List<(ulong Address, string Name, IReadOnlyList<byte[]> Data, short Rssi)> Heard { get; } = [];
    public string Radio { get; set; } = "on";
    public Exception? Throw { get; set; }
    public TaskCompletionSource? Gate { get; set; }
    public TaskCompletionSource<BleOpen>? OpenGate { get; set; }
    /// <summary>What an open answers when no gate is set; not found unless set.</summary>
    public Func<BleOpen>? Open { get; set; }
    public int Scans => Volatile.Read(ref _scans);
    public int Opens => Volatile.Read(ref _opens);
    public ulong? Address { get; private set; }
    private int _scans;
    private int _opens;

    public Task<BleOpen> OpenAsync(ulong address, Action<string> stage, CancellationToken ct)
    {
        Interlocked.Increment(ref _opens);
        Address = address;
        return OpenGate?.Task ?? Task.FromResult(Open?.Invoke() ?? new BleOpen(null, "not found"));
    }

    public async Task<(IReadOnlyList<(ulong Address, string Name, IReadOnlyList<byte[]> Data, short Rssi)> Heard, string Radio)> ScanAllAsync(TimeSpan duration, CancellationToken ct)
    {
        Interlocked.Increment(ref _scans);
        if (Gate is { } gate) await gate.Task;
        if (Throw is { } e) throw e;
        return ([.. Heard], Radio);
    }

    /// <summary>The owner's station as it advertised on 27.11.2026: AC200PL and digits, BLUETTI in the manufacturer data.</summary>
    public static (ulong, string, IReadOnlyList<byte[]>, short) Station(ulong address, string name, short rssi = -60, bool maker = true) =>
        (address, name, maker ? [[0x42, 0x4C, .. "BLUETTI"u8.ToArray(), 0x01]] : [], rssi);
}

/// <summary>design.md §4 First-run setup: the scan of POST /api/setup/scan, on a fake connector and a fake clock.</summary>
public sealed class SetupScanTests
{
    private static async Task<JsonElement> ScanAsync(SourcesWorld w)
    {
        var (status, body) = await w.SendAsync(SourcesWorld.Req("POST", "/api/setup/scan"));
        Assert.Equal(200, status);
        return body;
    }

    [Fact]
    public async Task A_scan_lists_recognised_stations_and_names_the_radio_state()
    {
        var c = new ScanConnector();
        c.Heard.Add(ScanConnector.Station(0xAABBCCDDEE01, "AC200PL2438012345", -55));               // name and maker data
        c.Heard.Add(ScanConnector.Station(0xAABBCCDDEE02, "", -70));                                 // maker data only: the model is picked by hand
        c.Heard.Add(ScanConnector.Station(0xAABBCCDDEE03, "EP500P1234", -80, maker: false));         // a known model name and digits only
        c.Heard.Add((0x112233445566, "Galaxy Buds", [], -40));                                       // not a station: never listed
        c.Heard.Add(ScanConnector.Station(0x112233445577, "AC200PLX", -45, maker: false));          // a model name not followed by digits
        using var w = new SourcesWorld(scanConnector: c);

        var body = await ScanAsync(w);
        Assert.Equal("on", body.GetProperty("radio").GetString());
        var found = body.GetProperty("stations").EnumerateArray()
            .Select(s => (s.GetProperty("address").GetString(), s.GetProperty("name").GetString(), s.GetProperty("model").GetString(), s.GetProperty("rssi").GetInt32())).ToArray();
        Assert.Equal([("AA:BB:CC:DD:EE:01", "AC200PL2438012345", "AC200PL", -55), ("AA:BB:CC:DD:EE:02", "", "", -70), ("AA:BB:CC:DD:EE:03", "EP500P1234", "EP500P", -80)], found);
        Assert.Equal(403, (await w.SendAsync(SourcesWorld.Req("POST", "/api/setup/scan", guarded: false))).Status);

        // Each radio state: off, no adapter, a watcher that failed; a scan meeting a Bluetooth read answers busy at once.
        foreach (var (radio, thrown) in new (string, Exception?)[] { ("off", null), ("none", null), ("failed", null), ("failed", new InvalidOperationException("the watcher threw")) })
        {
            using var r = new SourcesWorld(scanConnector: new ScanConnector { Radio = radio, Throw = thrown });
            var answer = await ScanAsync(r);
            Assert.Equal((radio, 0), (answer.GetProperty("radio").GetString(), answer.GetProperty("stations").GetArrayLength()));
        }

        var reading = new ScanConnector { OpenGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var busy = new SourcesWorld(scanConnector: reading);
        var read = busy.BleReader.ReadAsync(TestContext.Current.CancellationToken);   // a Bluetooth read in flight
        Assert.Equal("busy", (await ScanAsync(busy)).GetProperty("radio").GetString());
        Assert.Equal(0, reading.Scans);
        reading.OpenGate.SetResult(new BleOpen(null, "not found"));
        Assert.Null(await read);

        // And the other way: a poll that meets a running scan is a Bluetooth miss, nothing opened.
        var scanning = new ScanConnector { Gate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var held = new SourcesWorld(scanConnector: scanning);
        var pending = held.SendAsync(SourcesWorld.Req("POST", "/api/setup/scan"));
        Assert.Null(await held.BleReader.ReadAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, scanning.Opens);
        scanning.Gate.SetResult();
        Assert.Equal(200, (await pending).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_station_heard_in_two_packets_is_one_entry_with_the_name_of_either(bool nameFirst)
    {
        // As the owner's station on 27.11.2026: the manufacturer data in one packet, the local name in the scan response.
        (ulong, string, IReadOnlyList<byte[]>, short)[] packets =
        [
            ScanConnector.Station(0xAABBCCDDEE01, "", -62),
            ScanConnector.Station(0xAABBCCDDEE01, "AC200PL1234567", -70, maker: false),
        ];
        var c = new ScanConnector();
        c.Heard.AddRange(nameFirst ? packets.Reverse() : packets);
        c.Heard.Add((0x112233445566, "Galaxy Buds", [], -40));
        c.Heard.Add((0x112233445566, "", [], -41));
        using var w = new SourcesWorld(scanConnector: c);

        var found = (await ScanAsync(w)).GetProperty("stations").EnumerateArray()
            .Select(s => (s.GetProperty("address").GetString(), s.GetProperty("name").GetString(), s.GetProperty("model").GetString(), s.GetProperty("rssi").GetInt32())).ToArray();
        Assert.Equal([("AA:BB:CC:DD:EE:01", "AC200PL1234567", "AC200PL", -62)], found);
    }

    [Fact]
    public async Task Scans_closer_than_15_seconds_run_once_and_all_get_an_answer()
    {
        var c = new ScanConnector { Gate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        c.Heard.Add(ScanConnector.Station(0xAABBCCDDEE01, "AC200PL2438012345"));
        using var w = new SourcesWorld(scanConnector: c);

        var asks = Enumerable.Range(0, 3).Select(_ => w.SendAsync(SourcesWorld.Req("POST", "/api/setup/scan"))).ToArray();
        c.Gate.SetResult();
        var answers = await Task.WhenAll(asks);
        Assert.All(answers, a => Assert.Equal((200, 1), (a.Status, a.Body.GetProperty("stations").GetArrayLength())));
        Assert.Equal(1, c.Scans);

        w.Clock.Now = T0.AddSeconds(14);
        Assert.Equal(1, (await ScanAsync(w)).GetProperty("stations").GetArrayLength());
        Assert.Equal(1, c.Scans);   // the last answer, no new scan

        w.Clock.Now = T0.AddSeconds(16);
        await ScanAsync(w);
        Assert.Equal(2, c.Scans);
    }

    [Fact]
    public async Task A_scan_that_throws_an_unexpected_exception_fails_and_the_next_scan_runs()
    {
        var c = new ScanConnector { Throw = new ArgumentException("the stack threw something unlisted") };
        c.Heard.Add(ScanConnector.Station(0xAABBCCDDEE01, "AC200PL2438012345"));
        using var w = new SourcesWorld(scanConnector: c);

        Assert.Equal(("failed", 0), Radio(await ScanAsync(w)));
        c.Throw = null;
        w.Clock.Now = T0.AddSeconds(60);
        Assert.Equal(("on", 1), Radio(await ScanAsync(w)));
        Assert.Equal(2, c.Scans);
    }

    [Fact]
    public async Task A_failed_scan_is_not_given_again_and_try_again_scans_at_once()
    {
        var c = new ScanConnector { Throw = new InvalidOperationException("the watcher threw") };
        c.Heard.Add(ScanConnector.Station(0xAABBCCDDEE01, "AC200PL2438012345"));
        using var w = new SourcesWorld(scanConnector: c);

        Assert.Equal(("failed", 0), Radio(await ScanAsync(w)));
        c.Throw = null;
        w.Clock.Now = T0.AddSeconds(5);
        Assert.Equal(("on", 1), Radio(await ScanAsync(w)));
        Assert.Equal(2, c.Scans);
    }

    [Theory]
    [InlineData("off")]
    [InlineData("none")]
    public async Task A_scan_with_no_radio_is_not_given_again_once_Bluetooth_is_on(string radio)
    {
        var c = new ScanConnector { Radio = radio };
        using var w = new SourcesWorld(scanConnector: c);

        Assert.Equal((radio, 0), Radio(await ScanAsync(w)));
        c.Radio = "on";
        c.Heard.Add(ScanConnector.Station(0xAABBCCDDEE01, "AC200PL2438012345"));
        w.Clock.Now = T0.AddSeconds(5);
        Assert.Equal(("on", 1), Radio(await ScanAsync(w)));
    }

    [Fact]
    public async Task A_scan_the_stack_never_answers_fails_after_12_seconds()
    {
        var ct = TestContext.Current.CancellationToken;
        var c = new ScanConnector { Gate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var clock = new TimerClock(T0);
        var scan = new StationScan(c, null, clock, _ => { });

        var asked = scan.ScanAsync(ct);
        var (due, fire) = await clock.Created.WaitAsync(TimeSpan.FromSeconds(5), ct);   // hang guard only
        Assert.Equal(TimeSpan.FromSeconds(12), due);
        Assert.False(asked.IsCompleted);
        fire();
        var (stations, radio) = await asked.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal(("failed", 0), (radio, stations.Count));
        c.Gate.SetResult();
    }

    private static (string?, int) Radio(JsonElement answer) => (answer.GetProperty("radio").GetString(), answer.GetProperty("stations").GetArrayLength());
}

/// <summary>A clock whose timers fire only when the test says: <see cref="Created"/> gives the first timer's due time and its trigger.</summary>
internal sealed class TimerClock(DateTimeOffset start) : TimeProvider
{
    private readonly TaskCompletionSource<(TimeSpan Due, Action Fire)> _created = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<(TimeSpan Due, Action Fire)> Created => _created.Task;

    public override DateTimeOffset GetUtcNow() => start.ToUniversalTime();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        _created.TrySetResult((dueTime, () => callback(state)));
        return new Idle();
    }

    private sealed class Idle : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
