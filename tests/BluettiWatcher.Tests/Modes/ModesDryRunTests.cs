using System.Text.Json.Nodes;
using BluettiWatcher.Modes;
using BluettiWatcher.Modes.Broker;
using BluettiWatcher.Modes.Modules;

namespace BluettiWatcher.Tests.Modes;

/// <summary>A dry run decides and shows the mode but never writes or restores a resource: it logs what it would do.</summary>
public sealed class ModesDryRunTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("bw-modes-dry-").FullName;
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeMachine _m = new();
    private readonly List<string> _log = [];

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string JournalPath => Path.Combine(_dir, ModeJournal.FileName);

    [Fact]
    public async Task Select_EcoThenNormalUnderDryRun_WritesNothingAndLogsWhatItWould()
    {
        var config = new StationConfig { DataDir = _dir, DryRun = true, PowerMode = new PowerModeConfig { FlagPath = Path.Combine(_dir, "flag", "power-mode.json") } };
        _m.Values["plan"] = "high";
        using var engine = new ModesEngine(config, new ModuleRegistry([new FakeModule(BuiltInModes.PowerPlanType, _m)]), new ModesStore(_dir),
            new ModeJournal(JournalPath), new FakeFlagWriter(), _clock, _log.Add);
        engine.Start(_clock.Now.AddDays(-1));

        Assert.Equal((0, ""), await engine.SelectAsync("eco", TestContext.Current.CancellationToken));
        Assert.Equal("eco", engine.Snapshot.ModeId);
        Assert.Equal((0, ""), await engine.SelectAsync("normal", TestContext.Current.CancellationToken));

        Assert.Empty(_m.Writes);
        Assert.Equal("\"high\"", _m.Text("plan"));
        Assert.Equal("normal", engine.Snapshot.ModeId);
        Assert.Equal(2, _log.Count(l => l.Contains("dry run, would set plan", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Reconcile_LeavingAModeOwnedBeforeTheDryRun_RestoresNothingAndLetsNothingGo()
    {
        Mode eco = new()
        {
            Id = "eco", Name = "Eco", FlagWord = FlagWord.Eco,
            Actions = [new ModeAction { TypeId = "plan", Settings = new JsonObject { ["key"] = "plan/active", ["value"] = "saver" } }],
        };
        var registry = new ModuleRegistry([new FakeModule("plan", _m)]);
        _m.Values["plan/active"] = "high";
        await new ModeReconciler(registry, new ModeJournal(JournalPath), _clock).ReconcileAsync(eco, TestContext.Current.CancellationToken);
        _m.Writes.Clear();
        // The real service already went back: what the machine reads no longer matches the copied journal's write.
        _m.Values["plan/active"] = "high";

        var journal = new ModeJournal(JournalPath);
        var dry = new ModeReconciler(registry, journal, _clock, dryRun: _log.Add);
        dry.Replay(journal.Load().Records, _clock.Now.AddDays(-1));
        await dry.ReconcileAsync(new Mode { Id = "normal", Name = "Normal" }, TestContext.Current.CancellationToken);

        Assert.Empty(_m.Writes);
        Assert.Contains("dry run, would restore plan/active to \"high\"", _log);
        Assert.DoesNotContain(journal.Load().Records, r => r.Kind == JournalKind.Relinquished);
        Assert.Empty(dry.Snapshot.Restores);
    }

    /// <summary>A dry-run engine over <paramref name="modules"/>, its Eco running <paramref name="eco"/> and its Normal nothing.</summary>
    private ModesEngine DryEngine(IReadOnlyList<IActionModule> modules, params (string TypeId, string Settings)[] eco)
    {
        var defaults = BuiltInModes.Defaults(180, 180);
        var actions = eco.Select(a => new ModeAction { TypeId = a.TypeId, Settings = (JsonObject)JsonNode.Parse(a.Settings)! }).ToList();
        new ModesStore(_dir).Save(defaults with
        {
            Modes = [.. defaults.Modes.Select(m => m with { Actions = string.Equals(m.Id, BuiltInModes.Eco, StringComparison.Ordinal) ? actions : [] })],
        });
        var config = new StationConfig { DataDir = _dir, DryRun = true, PowerMode = new PowerModeConfig { FlagPath = Path.Combine(_dir, "flag", "power-mode.json") } };
        var engine = new ModesEngine(config, new ModuleRegistry(modules), new ModesStore(_dir), new ModeJournal(JournalPath), new FakeFlagWriter(), _clock, _log.Add);
        engine.Start(_clock.Now.AddDays(-1));
        return engine;
    }

    /// <summary>The journal's lines about resources, the mode changes left out.</summary>
    private List<JournalRecord> Records() => [.. new ModeJournal(JournalPath).Load().Records.Where(r => r.Kind != JournalKind.ModeEntered)];

    [Theory]
    [InlineData("""{"gpu":"0","limit":"min"}""")]
    [InlineData("""{"gpu":"0","percent":70}""")]
    [InlineData("""{"gpu":"0","watts":200}""")]
    public async Task Select_EcoThenNormalUnderDryRun_GpuLimitIsAppliedThenRestoredAndNeverWritten(string settings)
    {
        var smi = new FakeNvidiaSmi();
        var broker = new FakeAdminBroker((_, _) => new BrokerResult(true, null, null));
        using var engine = DryEngine([new GpuPowerLimitModule(smi, broker)], (BuiltInModes.GpuLimitType, settings));

        await engine.SelectAsync("eco", TestContext.Current.CancellationToken);
        Assert.Equal((ActionStatus.Applied, ""), engine.Snapshot.Actions.Select(a => (a.Status, a.Detail)).Single());
        await engine.SelectAsync("normal", TestContext.Current.CancellationToken);

        Assert.Equal([JournalKind.Prepared, JournalKind.Applied, JournalKind.Restored], Records().Select(r => r.Kind));
        Assert.Empty(engine.Snapshot.Restores);
        Assert.All(smi.Calls, c => Assert.Equal("query", c));
        Assert.Empty(broker.Calls);
    }

    [Fact]
    public async Task Start_DryRunRestartedInEco_GpuLimitStaysAppliedAndIsRestoredOnLeaving()
    {
        IActionModule[] modules = [new GpuPowerLimitModule(new FakeNvidiaSmi(), new FakeAdminBroker((_, _) => new BrokerResult(true, null, null)))];
        (string, string) gpu = (BuiltInModes.GpuLimitType, """{"gpu":"0","limit":"min"}""");
        using (var first = DryEngine(modules, gpu)) await first.SelectAsync("eco", TestContext.Current.CancellationToken);

        using var again = DryEngine(modules, gpu);
        await again.SelectAsync("eco", TestContext.Current.CancellationToken);
        Assert.Equal(ActionStatus.Applied, again.Snapshot.Actions.Single().Status);
        await again.SelectAsync("normal", TestContext.Current.CancellationToken);

        Assert.Equal(JournalKind.Restored, Records()[^1].Kind);
        Assert.DoesNotContain(Records(), r => r.Kind == JournalKind.Relinquished);
    }

    [Fact]
    public async Task Select_EcoThenNormalUnderDryRun_EveryModuleWhoseReadIsNotItsTargetIsAppliedThenLetGoCleanly()
    {
        var schemes = new FakePowerSchemes();
        var runner = new FakeRunner();
        var rgb = new FakeOpenRgb();
        var processes = new FakeProcessControl();
        foreach (string exe in (string[])["notes.exe", .. PhoneLinkModule.Processes]) processes.Running[exe] = 1;
        var broker = new FakeAdminBroker((_, _) => new BrokerResult(true, null, new JsonObject { ["file"] = "before.nip", ["sha256"] = "abc" }));
        var commands = new Dictionary<string, CommandSpec>(StringComparer.Ordinal) { ["on"] = new("on.exe", [], 20), ["off"] = new("off.exe", [], 20) };
        IActionModule[] modules =
        [
            new CpuPolicyModule(schemes), new DisplayOffTimeoutModule(schemes), new CommandPairModule(commands, runner, _log.Add), new RgbLightingModule(rgb, _log.Add),
            new ProcessCloseModule(processes, new JumpClock()), new PhoneLinkModule(processes, new JumpClock()), new NvidiaProfileModule(new OneProfile(), broker),
        ];
        using var engine = DryEngine(modules, ("windows.cpuPolicy", """{"plan":"active","maxStateAc":50,"boostDc":"disabled"}"""),
            ("display.offTimeout", """{"acMinutes":10,"dcMinutes":5}"""), (CommandPairModule.Id, """{"name":"pair","enter":"off","leave":"on"}"""),
            (RgbLightingModule.Id, """{"devices":[],"profile":"Night"}"""), (ProcessCloseModule.Id, """{"apps":["notes.exe"],"graceSec":1,"kill":true}"""),
            (PhoneLinkModule.Id, "{}"), (NvidiaProfileModule.TypeId, """{"file":"quiet.nip"}"""));

        await engine.SelectAsync("eco", TestContext.Current.CancellationToken);
        Assert.Equal(modules.Length, engine.Snapshot.Actions.Count);
        Assert.All(engine.Snapshot.Actions, a => Assert.Equal((a.TypeId, ActionStatus.Applied, ""), (a.TypeId, a.Status, a.Detail)));
        await engine.SelectAsync("normal", TestContext.Current.CancellationToken);

        var closed = Records().Where(r => r.Kind is not (JournalKind.Prepared or JournalKind.Applied)).ToList();
        Assert.Equal(11, closed.Count);   // 2 cpu, 2 display, pair, rgb and nvidia restored; 1 app and 3 Phone Link processes are not undone
        Assert.All(closed, r => Assert.Equal((r.Key, r.Key.StartsWith(ProcessCloser.Prefix, StringComparison.Ordinal) ? JournalKind.Dropped : JournalKind.Restored), (r.Key, r.Kind)));
        Assert.Empty(engine.Snapshot.Restores);
        Assert.Empty(schemes.Writes);
        Assert.Empty(runner.Runs);
        Assert.Empty(rgb.Calls);
        Assert.Empty(processes.CloseRequests);
        Assert.Empty(processes.Kills);
        Assert.All(broker.Calls, c => Assert.StartsWith(NvidiaProfileModule.ExportOperation, c, StringComparison.Ordinal));   // a read, no import
    }

    private sealed class OneProfile : INvidiaProfileFiles
    {
        public string? InspectorMissing() => null;
        public IReadOnlyList<string>? NipFiles() => ["quiet.nip"];
    }
}
