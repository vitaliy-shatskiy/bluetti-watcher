using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using BluettiWatcher.Modes;
using BluettiWatcher.Modes.Broker;
using BluettiWatcher.Modes.Modules;

namespace BluettiWatcher.Tests.Modes;

/// <summary>
/// A dry run in the data directory of real runs leaves nothing behind that changes what a later real run does, and the
/// baselines of the real runs survive it. Each engine here is one run of the program over the same directory and machine.
/// </summary>
public sealed class ModesDryRunLeavesNothingTests : IDisposable
{
    private const string Plan = "plan";

    private readonly string _dir = Directory.CreateTempSubdirectory("bw-modes-dry-nothing-").FullName;
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeMachine _m = new();
    private readonly FakeRunner _runner = new();
    private readonly FakeOpenRgb _rgb = new();
    private readonly FakeAdminBroker _broker = new((_, _) => new BrokerResult(true, null, new JsonObject { ["file"] = "before.nip", ["sha256"] = "abc" }));
    private readonly List<string> _log = [];
    private readonly List<string> _events = [];

    public ModesDryRunLeavesNothingTests() => _m.Values[Plan] = "high";

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string JournalPath => Path.Combine(_dir, ModeJournal.FileName);

    private string SettingsPath => Path.Combine(_dir, ModesStore.FileName);

    /// <summary>The commands run so far, as their configured names.</summary>
    private string Runs => string.Join(',', _runner.Runs.Select(r => Path.GetFileNameWithoutExtension(r.Exe)));

    /// <summary>Saves an Eco of <paramref name="eco"/> and a Normal of nothing, as the page would have.</summary>
    private void Save(params (string TypeId, string Settings)[] eco)
    {
        var defaults = BuiltInModes.Defaults(180, 180);
        var actions = eco.Select(a => new ModeAction { TypeId = a.TypeId, Settings = (JsonObject)JsonNode.Parse(a.Settings)! }).ToList();   // literals of this file
        new ModesStore(_dir).Save(defaults with
        {
            Modes = [.. defaults.Modes.Select(m => m with { Actions = string.Equals(m.Id, BuiltInModes.Eco, StringComparison.Ordinal) ? actions : [] })],
        });
    }

    private void SavePlanAndCommands() =>
        Save((Plan, """{"key":"plan","value":"saver"}"""), (CommandPairModule.Id, """{"name":"pair","enter":"pause","leave":"resume"}"""));

    private StationConfig Config(bool dry) =>
        new() { DataDir = _dir, DryRun = dry, PowerMode = new PowerModeConfig { FlagPath = Path.Combine(_dir, "flag", "power-mode.json") } };

    /// <summary>One run of the program: new modules (their memory ends with the process), the files of the directory.</summary>
    private ModesEngine Run(bool dry)
    {
        var commands = new Dictionary<string, CommandSpec>(StringComparer.Ordinal) { ["pause"] = new("pause.exe", [], 20), ["resume"] = new("resume.exe", [], 20) };
        IActionModule[] modules =
        [
            new FakeModule(Plan, _m), new CommandPairModule(commands, _runner, _log.Add), new RgbLightingModule(_rgb, _log.Add), new NvidiaProfileModule(new OneProfile(), _broker),
        ];
        var config = Config(dry);
        var engine = new ModesEngine(config, new ModuleRegistry(modules), ModesStore.For(config), ModeJournal.For(config), new FakeFlagWriter(), _clock, _log.Add,
            (kind, detail) => _events.Add($"{kind}: {detail}"));
        engine.Start(_clock.Now.AddDays(-1));
        return engine;
    }

    /// <summary>One run in which each of <paramref name="modes"/> is chosen in turn.</summary>
    private async Task RunAsync(bool dry, params string[] modes)
    {
        using var engine = Run(dry);
        foreach (string mode in modes) Assert.Equal((0, ""), await engine.SelectAsync(mode, Ct));
    }

    private void AssertNoDrift() => Assert.DoesNotContain(_events, e => e.StartsWith("mode-drift", StringComparison.Ordinal));

    [Fact]
    public async Task RealEco_DryNormal_RealNormal_RestoresTheRealBaselineAndRunsTheLeaveCommand()
    {
        SavePlanAndCommands();
        await RunAsync(dry: false, "eco");
        await RunAsync(dry: true, "normal");
        await RunAsync(dry: false, "normal");

        Assert.Equal("\"high\"", _m.Text(Plan));
        Assert.Equal("pause,resume", Runs);
        AssertNoDrift();
    }

    [Fact]
    public async Task DryEco_RealEco_AppliesEcoAndNoDriftIsSaid()
    {
        SavePlanAndCommands();
        await RunAsync(dry: true, "eco");
        await RunAsync(dry: false, "eco");

        Assert.Equal("\"saver\"", _m.Text(Plan));
        Assert.Equal("pause", Runs);
        AssertNoDrift();
    }

    [Fact]
    public async Task DryEco_RealNormal_RunsNothingLoadsNoProfileAndNoDriftIsSaid()
    {
        Save((Plan, """{"key":"plan","value":"saver"}"""), (CommandPairModule.Id, """{"name":"pair","enter":"pause","leave":"resume"}"""),
            (RgbLightingModule.Id, """{"devices":[],"profile":"Night"}"""));
        await RunAsync(dry: true, "eco");
        await RunAsync(dry: false, "normal");

        Assert.Equal("", Runs);
        Assert.Empty(_rgb.Calls);
        Assert.Empty(_m.Writes);
        AssertNoDrift();
    }

    [Fact]
    public async Task DryEco_PersonPicksSaver_RealNormal_LeavesThePersonsPlan()
    {
        SavePlanAndCommands();
        await RunAsync(dry: true, "eco");
        _m.Values[Plan] = "saver";
        await RunAsync(dry: false, "normal");

        Assert.Equal("\"saver\"", _m.Text(Plan));
    }

    [Fact]
    public async Task RealEco_DryRunOfManySwitches_RealNormal_RestoresTheRealBaseline()
    {
        Save((Plan, """{"key":"plan","value":"saver"}"""), (RgbLightingModule.Id, """{"devices":[],"profile":"Night"}"""));
        await RunAsync(dry: false, "eco");
        await RunAsync(dry: true, "normal", "eco", "normal", "eco");
        await RunAsync(dry: true, "eco", "normal");
        await RunAsync(dry: false, "normal");

        Assert.Equal("\"high\"", _m.Text(Plan));
        Assert.Equal(["off:", "profile:Night"], _rgb.Calls);
    }

    [Fact]
    public async Task RealNormal_DryEcoChosen_RealStart_StaysInTheModeOfTheRealRun()
    {
        SavePlanAndCommands();
        await RunAsync(dry: false, "normal");
        await RunAsync(dry: true, "eco");

        using var real = Run(dry: false);
        await real.StepAsync(new SelectorInput(null, null, null, null, _clock.Now), emergency: false, Ct);

        Assert.Equal("normal", real.Snapshot.ModeId);
        Assert.Equal("\"high\"", _m.Text(Plan));
        Assert.Empty(_runner.Runs);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("owned")]
    [InlineData("long journal")]
    [InlineData("torn tail")]
    [InlineData("corrupt journal")]
    [InlineData("corrupt settings")]
    [InlineData("retired action")]
    [InlineData("no-hibernate file")]
    public async Task DryRun_OverAnyDataDirectory_LeavesEveryFileAsItWas(string directory)
    {
        await PrepareAsync(directory);
        var before = Files();

        await RunAsync(dry: true, "eco", "normal", "eco");

        Assert.Equal(before, Files());
    }

    private async Task PrepareAsync(string directory)
    {
        if (string.Equals(directory, "empty", StringComparison.Ordinal)) return;
        SavePlanAndCommands();
        await RunAsync(dry: false, "eco");
        switch (directory)
        {
            case "long journal":
                await File.AppendAllLinesAsync(JournalPath, Enumerable.Range(1000, ModeJournal.KeepRecent + 50).Select(ModeEnteredLine), Ct);
                break;
            case "torn tail": await File.AppendAllTextAsync(JournalPath, "{\"seq\":99,\"ki", Ct); break;
            case "corrupt journal": await File.AppendAllTextAsync(JournalPath, "not json\n", Ct); break;
            case "corrupt settings": await File.WriteAllTextAsync(SettingsPath, "not json", Ct); break;
            case "retired action": Save((RetiredActions.TypeIds.First(), "{}")); break;
            case "no-hibernate file": await File.WriteAllTextAsync(Path.Combine(_dir, "no-hibernate"), "", Ct); break;
            default: break;   // owned: as the real Eco left it
        }
    }

    private string ModeEnteredLine(int seq) => JsonSerializer.Serialize(
        new JournalRecord { Seq = seq, At = _clock.Now, Kind = JournalKind.ModeEntered, ModeId = BuiltInModes.Eco }, ModesJson.Default.JournalRecord);

    private List<(string Name, string Text)> Files() =>
        [.. Directory.GetFiles(_dir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f => (Path.GetRelativePath(_dir, f), File.ReadAllText(f)))];

    [Theory]
    [InlineData("corrupt journal")]
    [InlineData("corrupt settings")]
    public async Task DryRun_OverAFileItCannotTrust_DoesNotSayItMovedIt(string directory)
    {
        await PrepareAsync(directory);

        using var dry = Run(dry: true);

        Assert.Contains("left as it is", Assert.Single(dry.Problems), StringComparison.Ordinal);
        Assert.DoesNotContain("moved", dry.Problems[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task DryRun_HandChangeAfterLeaving_IsTheBaselineOfTheNextEntry()
    {
        SavePlanAndCommands();
        using var dry = Run(dry: true);
        await dry.SelectAsync("eco", Ct);
        await dry.SelectAsync("normal", Ct);
        _m.Values[Plan] = "balanced";
        await dry.SelectAsync("eco", Ct);
        await dry.SelectAsync("normal", Ct);

        Assert.Equal("modes: dry run, would restore plan to \"balanced\"", _log.Last(l => l.Contains("would restore plan", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task DryRun_HandChangeInTheMode_IsTheBaselineOfTheNextEntry()
    {
        SavePlanAndCommands();
        using var dry = Run(dry: true);
        await dry.SelectAsync("eco", Ct);
        _m.Values[Plan] = "balanced";
        await dry.SelectAsync("normal", Ct);
        await dry.SelectAsync("eco", Ct);
        await dry.SelectAsync("normal", Ct);

        Assert.Equal("modes: dry run, would restore plan to \"balanced\"", _log.Last(l => l.Contains("would restore plan", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task DryRun_LeavingAndEnteringARealEco_LogsBothAsARealRunWouldDo()
    {
        SavePlanAndCommands();
        await RunAsync(dry: false, "eco");
        _log.Clear();
        await RunAsync(dry: true, "normal", "eco");

        Assert.Equal(["modes: dry run, would restore plan to \"high\"", "modes: dry run, would set plan to \"saver\""],
            _log.Where(l => l.Contains("dry run, would", StringComparison.Ordinal) && l.Contains(" plan ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task DryRun_NvidiaProfile_AsksTheBrokerForNoExport()
    {
        Save((NvidiaProfileModule.TypeId, """{"file":"quiet.nip"}"""));
        using (var dry = Run(dry: true))
        {
            await dry.SelectAsync("eco", Ct);
            Assert.Equal((ActionStatus.Applied, ""), dry.Snapshot.Actions.Select(a => (a.Status, a.Detail)).Single());
            await dry.SelectAsync("normal", Ct);
            await dry.SelectAsync("eco", Ct);
            Assert.Equal((ActionStatus.Applied, ""), dry.Snapshot.Actions.Select(a => (a.Status, a.Detail)).Single());
        }

        Assert.Empty(_broker.Calls);
    }

    [Fact]
    public async Task DryRun_NvidiaProfileOfARealEco_IsLeftAndEnteredWithNoExport()
    {
        Save((NvidiaProfileModule.TypeId, """{"file":"quiet.nip"}"""));
        await RunAsync(dry: false, "eco");
        Assert.NotEmpty(_broker.Calls);   // a real run exports
        _broker.Calls.Clear();

        await RunAsync(dry: true, "eco", "normal", "eco", "normal");

        Assert.Empty(_broker.Calls);
    }

    [Fact]
    public void Program_OpensTheSettingsAndTheJournalForTheConfiguredRun()
    {
        string program = File.ReadAllText(Path.Combine(Repo(), "src", "BluettiWatcher", "Program.cs"));
        Assert.Contains("ModesStore.For(config)", program, StringComparison.Ordinal);
        Assert.Contains("ModeJournal.For(config)", program, StringComparison.Ordinal);
    }

    private static string Repo([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));   // a compiled file's path always has a directory

    private sealed class OneProfile : INvidiaProfileFiles
    {
        public string? InspectorMissing() => null;
        public IReadOnlyList<string>? NipFiles() => ["quiet.nip"];
    }
}
