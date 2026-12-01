using System.Globalization;
using BluettiWatcher.Modes;

namespace BluettiWatcher.Tests.Modes;

/// <summary>When a manual eco ends: its timer, the pass that catches a timer that never fired, and the selector's decision.</summary>
public sealed class ManualEcoTimerTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Noon = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly string _dir = Directory.CreateTempSubdirectory("bw-manual-eco-timer-").FullName;
    private readonly TimerClock _clock = new(Noon);
    private readonly FakeFlagWriter _flag = new();
    private readonly ModesEngine _engine;

    public ManualEcoTimerTests()
    {
        _engine = new ModesEngine(new StationConfig { DataDir = _dir }, new ModuleRegistry([new FakeModule(BuiltInModes.PowerPlanType, new FakeMachine())]), new ModesStore(_dir),
            new ModeJournal(Path.Combine(_dir, ModeJournal.FileName)), _flag, _clock, _ => { });
        _engine.Start(Noon.AddDays(-1));
    }

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task EndTimer_AtTheEnd_EndsEcoWithNoPoll()
    {
        await _engine.EcoUntilAsync(Noon.AddMinutes(30), Ct);
        Assert.Equal(TimeSpan.FromMinutes(30), _clock.Due);

        _clock.Now = Noon.AddMinutes(30);
        _clock.Fire();
        await _engine.EndPass;

        Assert.Equal([FlagWord.Eco, FlagWord.Normal], _flag.Written);
    }

    [Fact]
    public async Task EndTimer_EndOverADayAhead_DueAtMostADayThenArmedAgain()
    {
        await _engine.EcoUntilAsync(Noon.AddHours(24).AddSeconds(30), Ct);
        Assert.Equal(TimeSpan.FromDays(1), _clock.Due);

        _clock.Now = Noon.AddDays(1);
        _clock.Fire();
        await _engine.EndPass;

        Assert.Equal(TimeSpan.FromSeconds(30), _clock.Due);
        Assert.Equal([FlagWord.Eco], _flag.Written);
    }

    [Fact]
    public async Task Poll_TimerNeverFiredAcrossASleep_EndsEco()
    {
        await _engine.EcoUntilAsync(Noon.AddMinutes(30), Ct);
        _clock.Now = Noon.AddHours(3);

        await _engine.StepAsync(new SelectorInput(true, TimeSpan.FromHours(1), 80, null, _clock.GetLocalNow()), emergency: false, Ct);

        Assert.Equal([FlagWord.Eco, FlagWord.Normal], _flag.Written);
    }

    [Fact]
    public async Task NothingToPoll_TimerNeverFiredAcrossASleep_LoopPassEndsEco()
    {
        await _engine.EcoUntilAsync(Noon.AddMinutes(30), Ct);
        _clock.Now = Noon.AddHours(3);

        await _engine.TakeOverDirectEcoAsync(Ct);

        Assert.Equal([FlagWord.Eco, FlagWord.Normal], _flag.Written);
    }

    [Fact]
    public async Task EndTimer_FiredAfterThePollEndedIt_NothingMore()
    {
        await _engine.EcoUntilAsync(Noon.AddMinutes(30), Ct);
        _clock.Now = Noon.AddHours(3);
        await _engine.TakeOverDirectEcoAsync(Ct);

        _clock.Fire();
        await _engine.EndPass;

        Assert.Equal([FlagWord.Eco, FlagWord.Normal], _flag.Written);
    }

    [Fact]
    public void Decide_PastTheEnd_AutoWithItsLastPick()
    {
        var s = Held(Noon) with { Selection = Held(Noon).Selection with { AutoModeId = BuiltInModes.Max } };

        var d = ModeSelector.Decide(s, new SelectorInput(null, null, null, null, Noon, TimeZoneInfo.Utc));

        Assert.Equal((BuiltInModes.Max, SelectionKind.Auto), (d.ModeId, d.Selection.Kind));
        Assert.Null(d.Selection.Until);
    }

    [Fact]
    public void Decide_EndFartherAheadThanAnyEco_Auto()
    {
        var d = ModeSelector.Decide(Held(Noon.AddDays(60)), new SelectorInput(null, null, null, null, Noon, TimeZoneInfo.Utc));

        Assert.Equal(SelectionKind.Auto, d.Selection.Kind);
    }

    [Fact]
    public void Decide_BeforeTheEnd_ReasonNamesIt()
    {
        var d = ModeSelector.Decide(Held(Noon.AddMinutes(30)), new SelectorInput(null, null, null, null, Noon, TimeZoneInfo.Utc));

        Assert.Equal((BuiltInModes.Eco, "manual until " + Noon.AddMinutes(30).ToString("HH:mm", CultureInfo.InvariantCulture)), (d.ModeId, d.Reason));
    }

    [Fact]
    public async Task Reason_EndPastTheClockChange_NamesTheClockOfThatTime()
    {
        // Kyiv leaves summer time on 25.10.2026 at 04:00 (01:00 UTC): 02:30 UTC is 04:30 there.
        _clock.Zone = TimeZoneInfo.FindSystemTimeZoneById("FLE Standard Time");
        _clock.Now = new DateTimeOffset(2026, 10, 24, 20, 0, 0, TimeSpan.Zero);

        await _engine.EcoUntilAsync(new DateTimeOffset(2026, 10, 25, 2, 30, 0, TimeSpan.Zero), Ct);

        Assert.Equal("manual until 04:30", _engine.Reason);
    }

    private static ModesSettings Held(DateTimeOffset until) =>
        BuiltInModes.Defaults(180, 180) with { Selection = Selection.Auto.Held(BuiltInModes.Eco, until) };

    /// <summary>A clock whose timer fires when the test says so.</summary>
    private sealed class TimerClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;
        public TimeSpan? Due { get; private set; }
        public Action Fire { get; private set; } = () => { };

        public override TimeZoneInfo LocalTimeZone => Zone;

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Due = dueTime;
            Fire = () => callback(state);
            return new Still();
        }

        private sealed class Still : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
