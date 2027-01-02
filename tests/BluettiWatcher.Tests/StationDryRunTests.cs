using System.Runtime.CompilerServices;
using BluettiWatcher.Decision;
using BluettiWatcher.Http;
using BluettiWatcher.Io;
using BluettiWatcher.Modes;
using BluettiWatcher.Modes.Broker;
using BluettiWatcher.Storage;
using BluettiWatcher.Runtime;
using BluettiWatcher.Tests.Install;
using BluettiWatcher.Tests.Modes;
using static BluettiWatcher.Tests.Fx;

namespace BluettiWatcher.Tests;

/// <summary>
/// A dry run over the station.db of real runs: what it decided and did not do is its own (the wake, the decision state, the
/// events), what it observed is kept (readings). Each <see cref="Run"/> is one run of the program over the same directory.
/// </summary>
public sealed class StationDryRunTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("bw-station-dry-").FullName;
    private readonly ManualClock _clock = new(T0);
    private readonly List<string> _real = [];
    private readonly FakeRunner _runner = new();
    private readonly FakeScheduledTasks _tasks = new();
    private readonly FakeActions _actions = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private StationConfig Config(bool dry) =>
        new() { DataDir = _dir, DryRun = dry, WakeEveryMinutes = 45, WakeFloorPercent = 0, MainsLostSec = 300, MainsBackSec = 300 };

    /// <summary>One run: the store and the actions are opened as the program opens them, the real run's on fakes.</summary>
    private sealed class Run : IDisposable
    {
        private readonly ManualClock _clock;
        private readonly QueueReader _reader = new();
        private readonly ModesEngine? _modes;

        public Run(StationDryRunTests w, bool dry, bool modes = false, IHibernator? hibernator = null, FlagView? flag = null)
        {
            _clock = w._clock;
            var config = w.Config(dry);
            Store = StationStore.For(config);
            Keeper = new WakeKeeper(config, dry ? new ScheduledWakeTask(config, w._tasks, _ => { }) : new FakeWakeTask(w._real), Store, _ => { });
            if (modes)
            {
                _modes = new ModesEngine(config, new ModuleRegistry([]), ModesStore.For(config), ModeJournal.For(config), new FakeFlagWriter(), _clock, _ => { });
                _modes.Start(_clock.Now.AddDays(-1));
            }
            Service = new StationService(config, _reader, dry ? new PowerModeAdapter(config, w._runner, _ => { }) : w._actions,
                hibernator ?? (dry ? new DryRunHibernator(_ => { }) : new LoggingHibernator(w._real, _clock)), new FixedFlag(flag ?? Station), Store, _clock, _ => { }, Keeper)
            {
                Modes = _modes,
            };
            Api = new StationApi(config, Service, Store, _clock, T0);
        }

        public StationStore Store { get; }
        public WakeKeeper Keeper { get; }
        public StationService Service { get; }
        public StationApi Api { get; }

        public IEnumerable<string> Kinds => Store.Events(0, long.MaxValue).Select(e => e.Kind);

        /// <summary>The poll at <paramref name="minute"/>, each fresh reading it takes the same.</summary>
        public async Task PollAsync(int minute, Reading reading)
        {
            _clock.Now = T0.AddMinutes(minute);
            _reader.Default = reading;
            await Service.PollAsync(Ct);
        }

        /// <summary>On battery at 4 % every two minutes from <paramref name="minute"/> until the decision hibernates, 14 minutes on.</summary>
        public async Task LowAsync(int minute)
        {
            for (int m = 0; m <= 14; m += 2) await PollAsync(minute + m, Bat(4));
        }

        public void Dispose()
        {
            Service.Dispose();
            _modes?.Dispose();
            Store.Dispose();
        }
    }

    /// <summary>What a later real run reads of the decisions: the state, the wake and the events, as they are stored.</summary>
    private string Stored()
    {
        using var store = new StationStore(Path.Combine(_dir, "station.db"));
        return string.Join('\n', [store.GetMeta("state") ?? "none", store.GetMeta("wake") ?? "none",
            .. store.Events(0, long.MaxValue).Where(e => e.Kind is not ("missed" or "rejected")).Select(e => e.ToString())]);
    }

    /// <summary>A real run that hibernated at T0+14, its wake armed for T0+59.</summary>
    private async Task RealHibernationAsync()
    {
        using var real = new Run(this, dry: false);
        await real.LowAsync(0);
        Assert.Equal(["arm 20:59", "hibernate 20:14"], _real);
    }

    [Fact]
    public async Task DryRunArmsTheWake_RealStartInItsWindowLowOnBattery_DoesNotHibernate()
    {
        await RealHibernationAsync();
        using (var real = new Run(this, dry: false)) await real.PollAsync(59, Grid(4));   // resumed on mains: nothing armed
        const int day = 24 * 60;
        using (var dry = new Run(this, dry: true))
        {
            await dry.LowAsync(day);
            Assert.True(dry.Keeper.Status.Armed);   // as the dry run's page shows it
        }
        _real.Clear();

        using var later = new Run(this, dry: false);
        await later.PollAsync(day + 59, Bat(4));

        Assert.Empty(_real);
        Assert.False(later.Keeper.Status.Armed);
    }

    [Fact]
    public async Task DryRunDisarms_TaskReallyArmed_RealRunStillKnowsAndUsesIt()
    {
        await RealHibernationAsync();
        using (var dry = new Run(this, dry: true))
        {
            await dry.PollAsync(30, Grid(4));
            Assert.False(dry.Keeper.Status.Armed);
        }
        _real.Clear();

        using var real = new Run(this, dry: false);
        Assert.Equal((true, T0.AddMinutes(59)), (real.Keeper.Status.Armed, real.Keeper.Status.WakeAt!.Value));   // armed: it has a time
        await real.PollAsync(59, Bat(4));
        Assert.Equal(["arm 21:44", "hibernate 20:59"], _real);
    }

    [Fact]
    public async Task DryRunPicksAMode_RealRunNeitherHoldsNorRunsIt()
    {
        using (var dry = new Run(this, dry: true, flag: Flag()))
        {
            Assert.True((await dry.Service.SetModeAsync(ManualMode.Max, Ct)).Ok);
            Assert.Equal((ManualMode.Max, ManualMode.Max), (dry.Service.State.Manual, dry.Service.State.ModePending!.Value));   // pending: just set
        }

        using var real = new Run(this, dry: false, flag: Flag());
        Assert.Equal((ManualMode.Auto, (ManualMode?)null), (real.Service.State.Manual, real.Service.State.ModePending));
        await real.Service.ApplyPendingAsync(Ct);
        Assert.Empty(_actions.Calls);
    }

    [Fact]
    public async Task RealChoiceWaiting_DryRunAppliesIt_RealRunStillRunsIt()
    {
        using (var real = new Run(this, dry: false, flag: Flag())) await real.Service.SetModeAsync(ManualMode.Eco, Ct);
        using (var dry = new Run(this, dry: true, flag: Flag()))
        {
            await dry.Service.ApplyPendingAsync(Ct);
            Assert.Null(dry.Service.State.ModePending);
            Assert.Contains("mode-applied", dry.Kinds);
        }

        using var later = new Run(this, dry: false, flag: Flag());
        Assert.Equal(ManualMode.Eco, later.Service.State.ModePending);
        await later.Service.ApplyPendingAsync(Ct);
        Assert.Single(_actions.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DryRunSeesMainsBack_RealHibernationAndLiftAreNotCompleted(bool modes)
    {
        using (var real = new Run(this, dry: false, modes)) await real.LowAsync(0);
        string before = Stored();
        using (var dry = new Run(this, dry: true, modes))
        {
            for (int m = 20; m <= 32; m += 2) await dry.PollAsync(m, Grid(5));
            Assert.False(dry.Service.State.Cut);
            if (modes) Assert.Contains("mains-back", dry.Kinds);
            Assert.False(dry.Service.State.Fired[(int)LevelStep.Hibernate]);
        }

        Assert.Equal(before, Stored());
        using var later = new Run(this, dry: false, modes);
        Assert.True(later.Service.State.Cut);
        Assert.True(later.Service.State.Fired[(int)LevelStep.Hibernate]);
    }

    /// <summary>What the file says while the hibernation runs: what a run that starts after a kill there would read.</summary>
    private sealed class FileSeenAtHibernate(Func<string> stored) : IHibernator
    {
        public List<string> Seen { get; } = [];

        public Task<bool> HibernateAsync(CancellationToken ct)
        {
            Seen.Add(stored());
            return Task.FromResult(false);
        }
    }

    [Fact]
    public async Task DryRunKilledWhileItHibernates_NothingIsStoredAsDone()
    {
        using (var real = new Run(this, dry: false)) await real.PollAsync(-60, Grid(50));
        string before = Stored();
        var killed = new FileSeenAtHibernate(Stored);
        using (var dry = new Run(this, dry: true, hibernator: killed)) await dry.LowAsync(0);

        Assert.NotEmpty(killed.Seen);
        Assert.All(killed.Seen, seen => Assert.Equal(before, seen));
    }

    [Fact]
    public async Task DryRunThroughAWholeCut_LeavesTheStoredStateWakeAndEventsAsTheyWere()
    {
        using (var real = new Run(this, dry: false, modes: true)) await real.PollAsync(-60, Grid(50));
        string before = Stored();
        using (var dry = new Run(this, dry: true, modes: true, flag: Flag()))
        {
            await dry.Service.SetModeAsync(ManualMode.Auto, Ct);
            for (int m = -40; m <= -30; m += 2) await dry.PollAsync(m, Bat(40));
            for (int m = -28; m <= -14; m += 2) await dry.PollAsync(m, Grid(40));
            await dry.LowAsync(0);
            for (int m = 16; m <= 30; m += 2) await dry.PollAsync(m, Grid(5));
            // Its own page shows what it decided.
            Assert.Superset(new HashSet<string>(["eco-on", "hibernate", "hibernate-skipped", "wake-armed", "wake-disarmed"], StringComparer.Ordinal),
                new HashSet<string>(dry.Kinds, StringComparer.Ordinal));
        }

        Assert.Equal(before, Stored());
    }

    [Fact]
    public async Task DryRunReadings_AreInTheHistoryOfTheRealRun()
    {
        using (var dry = new Run(this, dry: true))
        {
            await dry.PollAsync(0, Grid(50));
            await dry.PollAsync(2, Grid(51));
        }

        using var real = new Run(this, dry: false);
        Assert.Equal([50, 51], real.Store.History(0, long.MaxValue, 1).Select(r => r.Soc!.Value));
        Assert.Equal((2, 0), real.Store.Counts());
    }

    [Fact]
    public void DryRunEcoOn_IsOnItsPageAndNeverInTheLearnedModel()
    {
        _clock.Now = T0;
        using (var dry = new Run(this, dry: true, flag: Flag()))
        {
            // A cut of three and a half hours whose load falls 4 minutes in, then mains: with an eco-on there, an eco profile is learned.
            double soc = 100;
            var t = T0.AddMinutes(-260);
            for (int m = 0; m < 210; m++, t = t.AddMinutes(1))
            {
                double load = m >= 4 ? 200 : 300;
                dry.Store.AddReading(t, new Reading(Math.Ceiling(soc - 1e-9), 0, load, "INVERTER_OUTPUT"), ReadingStatus.Accepted, "");
                soc -= load / (2304 * 0.85) * 100 / 60;
            }
            dry.Store.AddEvent(T0.AddMinutes(-256), "eco-on", "test");
            for (; t < T0; t = t.AddMinutes(1)) dry.Store.AddReading(t, Grid(70), ReadingStatus.Accepted, "");
            dry.Api.Runtime(Grid(70), T0);
            Assert.Contains("eco-on", dry.Kinds);
        }

        using var real = new Run(this, dry: false, flag: Flag());
        string model = real.Store.GetMeta(StationApi.ModelKey)!;   // the readings are real: the dry run stored a model of them
        Assert.Null(FittedRuntime.Parse(model, Config(dry: false))!.Eco);
        Assert.Empty(real.Store.EventTimes("eco-on", 0, long.MaxValue));
    }

    /// <summary>What the station or the schedule said is a fact whoever heard it; everything else is the run's own.</summary>
    [Theory]
    [InlineData("grid-voltage-high", true)]
    [InlineData("station-warning", true)]
    [InlineData("station-fault", true)]
    [InlineData("station-alarm-cleared", true)]
    [InlineData("station-hot", true)]
    [InlineData("dtek-watcher-changed", true)]
    [InlineData("dtek-watcher-queue-changed", true)]
    [InlineData("dtek-watcher-failed", true)]
    [InlineData("dtek-watcher-ok", true)]
    [InlineData("eco-on", false)]
    [InlineData("mains-back", false)]
    [InlineData("emergency-on", false)]
    [InlineData("stop", false)]
    [InlineData("hibernate", false)]
    [InlineData("hibernate-warning", false)]
    [InlineData("hibernate-refused", false)]
    [InlineData("wake-armed", false)]
    [InlineData("wake-disarmed", false)]
    [InlineData("mode", false)]
    [InlineData("mode-applied", false)]
    [InlineData("mode-changed", false)]
    [InlineData("mode-drift", false)]
    [InlineData("action", false)]
    [InlineData("action-failed", false)]
    [InlineData("broker-stale", false)]
    [InlineData("config-warning", false)]
    [InlineData("a-kind-of-tomorrow", false)]
    public void DryRunEvent_IsShownAndToldByItsOwnRun_AndKeptOnlyWhenObserved(string kind, bool kept)
    {
        var told = new List<string>();
        using (var dry = StationStore.For(Config(dry: true)))
        {
            dry.EventAdded = (k, _) => told.Add(k);
            dry.AddEvent(T0, kind, "detail");
            Assert.Equal(new EventRow(T0.ToUnixTimeSeconds(), kind, "detail"), Assert.Single(dry.Events(0, long.MaxValue)));
            Assert.Empty(dry.Events(0, T0.ToUnixTimeSeconds()));
        }

        Assert.Equal([kind], told);
        using var real = StationStore.For(Config(dry: false));
        Assert.Equal(kept ? [kind] : [], real.Events(0, long.MaxValue).Select(e => e.Kind));
    }

    [Fact]
    public void DryRunEvents_MixWithTheStoredOnesByTimeAndLimit()
    {
        using (var real = StationStore.For(Config(dry: false)))
        {
            real.AddEvent(T0, "mode", "stored 1");
            real.AddEvent(T0.AddMinutes(2), "mode", "stored 2");
        }
        using var dry = StationStore.For(Config(dry: true));
        dry.AddEvent(T0.AddMinutes(1), "mode", "dry 1");
        dry.AddEvent(T0.AddMinutes(3), "mode", "dry 2");

        Assert.Equal(["stored 1", "dry 1", "stored 2", "dry 2"], dry.Events(0, long.MaxValue).Select(e => e.Detail));
        Assert.Equal(["stored 2", "dry 2"], dry.Events(0, long.MaxValue, 2).Select(e => e.Detail));
    }

    [Theory]
    [InlineData("stationChangedAt")]
    [InlineData("runtimeEfficiency")]
    [InlineData("runtimeModel")]
    [InlineData("cloudHistoryCalls")]
    [InlineData("cloudHistoryDone")]
    [InlineData("cloudHistorySerial")]
    [InlineData("dtekWatcher")]
    [InlineData("dtekWatcherLateness")]
    [InlineData("dtekWatcherHistory")]
    public void DryRunMeta_OfWhatWasObservedOrPickedByAPerson_IsKept(string key)
    {
        using (var dry = StationStore.For(Config(dry: true))) dry.SetMeta(key, "value");

        using var real = StationStore.For(Config(dry: false));
        Assert.Equal("value", real.GetMeta(key));
    }

    [Fact]
    public async Task DryRunTellsAStaleBroker_RealRunTellsItToo()
    {
        var stale = new BrokerStatus("stale", "1.10.0", "the admin broker is older");
        var told = new List<string>();
        foreach (bool dry in (bool[])[true, false])
        {
            await new BrokerStaleNotice(() => stale, "1.10.1", Path.Combine(_dir, "broker-stale-noticed"), (_, _) => Task.CompletedTask,
                (kind, _) => told.Add($"{kind} {dry}"), _ => { }, dry).RunAsync(Ct);
        }

        Assert.Equal(["broker-stale True", "broker-stale False"], told);
    }

    [Fact]
    public void Program_OpensTheStoreAndTheBrokerNoticeForTheConfiguredRun()
    {
        string program = File.ReadAllText(Path.Combine(Repo(), "src", "BluettiWatcher", "Program.cs"));
        Assert.Contains("using var store = StationStore.For(config);", program, StringComparison.Ordinal);
        Assert.Contains("addEvent, log, config.DryRun).RunAsync(ct)", program, StringComparison.Ordinal);
    }

    private static string Repo([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));   // a compiled file's path always has a directory
}
