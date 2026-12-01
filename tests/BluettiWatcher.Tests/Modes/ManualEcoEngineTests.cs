using System.Globalization;
using BluettiWatcher.Modes;
using static BluettiWatcher.Tests.Modes.ManualEcoWorld;

namespace BluettiWatcher.Tests.Modes;

/// <summary>The engine's manual eco with an end: what it becomes of it at its end, after a restart, and beside the page's picks and emergencies.</summary>
public sealed class ManualEcoEngineTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<DateTimeOffset> EcoAsync(ManualEcoWorld w, int minutes = 30)
    {
        var until = w.Clock.Now.AddMinutes(minutes);
        Assert.Equal((0, ""), await w.Engine.EcoUntilAsync(until, Ct));
        return until;
    }

    private static void Pass(ManualEcoWorld w) => w.Clock.Now = w.Clock.Now.AddMinutes(31);

    [Fact]
    public async Task EcoUntil_OnMains_FlagCarriesTheEndAndNoDebt()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);

        var until = await EcoAsync(w);

        Assert.Equal((Saver, CapWatts, "eco", "manual", "station"), (w.Plan, w.Watts, w.Flag.Mode, w.Flag.Source, w.Flag.By));
        Assert.InRange((w.Flag.UntilAt!.Value - until).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Assert.False(w.Flag.Owes || w.EndTask);
    }

    [Fact]
    public async Task End_DuringACut_EcoStaysWithTheStation()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await EcoAsync(w);
        await w.StepAsync(mains: false);

        Pass(w);
        await w.StepAsync(mains: false);

        Assert.Equal((Saver, CapWatts, "eco", "station", ""), (w.Plan, w.Watts, w.Flag.Mode, w.Flag.Source, w.Flag.Until));
        Assert.Equal(SelectionKind.Auto, w.Engine.Settings.Selection.Kind);
    }

    [Fact]
    public async Task End_AfterACut_EcoHeldTillItThenNormal()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await EcoAsync(w);
        await w.StepAsync(mains: false);
        await w.StepAsync(mains: true);
        Assert.Equal((Saver, "eco"), (w.Plan, w.Flag.Mode));

        Pass(w);
        await w.StepAsync(mains: true);

        Assert.Equal((Balanced, DefaultWatts, "normal"), (w.Plan, w.Watts, w.Flag.Mode));
    }

    [Theory]
    [InlineData(true, Balanced, DefaultWatts, "normal")]
    [InlineData(false, Saver, CapWatts, "eco")]
    public async Task End_AcrossARestart_RightModeOnTheFirstPoll(bool mains, string plan, string watts, string mode)
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await EcoAsync(w);
        await w.StepAsync(mains);

        Pass(w);
        w.Restart();
        await w.StepAsync(mains);

        Assert.Equal((plan, watts, mode), (w.Plan, w.Watts, w.Flag.Mode));
    }

    [Fact]
    public async Task Restart_BeforeTheEnd_EcoStillHeld()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await EcoAsync(w);

        w.Restart();
        await w.StepAsync(mains: true);

        Assert.Equal((Saver, "eco"), (w.Plan, w.Flag.Mode));
        Pass(w);
        await w.StepAsync(mains: true);
        Assert.Equal((Balanced, DefaultWatts), (w.Plan, w.Watts));
    }

    [Fact]
    public async Task EcoUntil_AgainWithALaterEnd_TheLaterOneHolds()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await EcoAsync(w);
        await EcoAsync(w, minutes: 90);

        Pass(w);
        await w.StepAsync(mains: true);

        Assert.Equal((Saver, "eco"), (w.Plan, w.Flag.Mode));
    }

    [Fact]
    public async Task EcoUntil_EcoPickedOnThePage_PickKeptWithNoEnd()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await w.Engine.SelectAsync(BuiltInModes.Eco, Ct);

        await EcoAsync(w);
        Pass(w);
        await w.StepAsync(mains: true);

        Assert.Equal((Saver, "eco", ""), (w.Plan, w.Flag.Mode, w.Flag.Until));
    }

    [Fact]
    public async Task Select_EcoOnThePageOverAManualEco_NoLongerEnds()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await EcoAsync(w);

        await w.Engine.SelectAsync(BuiltInModes.Eco, Ct);
        Pass(w);
        await w.StepAsync(mains: true);

        Assert.Equal((Saver, "eco"), (w.Plan, w.Flag.Mode));
    }

    [Fact]
    public async Task DirectEco_EcoPickedOnThePage_PickKeptWithNoEnd()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await w.Engine.SelectAsync(BuiltInModes.Eco, Ct);
        w.DirectEco();

        await w.StepAsync(mains: true);
        Pass(w);
        await w.StepAsync(mains: true);

        Assert.Equal((Saver, "eco", ""), (w.Plan, w.Flag.Mode, w.Flag.Until));
        Assert.False(w.Flag.Owes);
    }

    [Fact]
    public async Task ReleaseEco_PagePick_Kept()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await w.Engine.SelectAsync(BuiltInModes.Eco, Ct);

        await w.Engine.ReleaseEcoAsync(null, Ct);

        Assert.Equal("eco", w.Flag.Mode);
    }

    [Fact]
    public async Task ReleaseEco_EndOfAnEarlierEco_LaterOneKept()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await EcoAsync(w);

        await w.Engine.ReleaseEcoAsync(w.Clock.Now.AddMinutes(10), Ct);

        Assert.Equal("eco", w.Flag.Mode);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1500)]
    public async Task EcoUntil_EndNotInTheNextDay_Refused(int minutes)
    {
        using var w = new ManualEcoWorld();

        Assert.Equal(400, (await w.Engine.EcoUntilAsync(w.Clock.Now.AddMinutes(minutes), Ct)).Status);
    }

    [Fact]
    public async Task EcoUntil_StationEmergency_Refused()
    {
        using var w = new ManualEcoWorld { Emergency = true };
        await w.StepAsync(mains: false);

        Assert.Equal(409, (await w.Engine.EcoUntilAsync(w.Clock.Now.AddMinutes(30), Ct)).Status);
    }

    [Fact]
    public async Task End_EmergencySwitchedOnByHand_EmergencyStays()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await EcoAsync(w);
        Assert.Equal(0, w.Switch("on").Code);

        Pass(w);
        await w.StepAsync(mains: true);

        Assert.Equal("emergency", w.Flag.Mode);
    }

    [Fact]
    public async Task End_StationEmergency_EmergencyStaysThenTheAutoModesWord()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await EcoAsync(w);
        Assert.Equal(0, w.Switch("on", "-Source", "station").Code);
        w.Emergency = true;

        Pass(w);
        await w.StepAsync(mains: false);
        Assert.Equal("emergency", w.Flag.Mode);

        w.Emergency = false;
        await w.StepAsync(mains: true);
        Assert.Equal("normal", w.Flag.Mode);
    }

    [Fact]
    public async Task DirectEco_ReplacedByAStationEmergency_TakenOverAndEmergencyKept()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        w.DirectEco();
        Assert.Equal(0, w.Switch("on", "-Source", "station").Code);
        w.Emergency = true;

        await w.StepAsync(mains: false);

        Assert.Equal(("emergency", false), (w.Flag.Mode, w.Flag.Owes));
        Assert.True(w.Engine.Settings.Selection.TimedEco);
        w.Emergency = false;
        await w.StepAsync(mains: true);
        Assert.Equal(("eco", Saver), (w.Flag.Mode, w.Plan));
    }

    [Fact]
    public async Task TakeOver_BeforeTheFirstPoll_EmergencyInTheFlagKept()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        w.DirectEco();
        Assert.Equal(0, w.Switch("on", "-Source", "station").Code);
        w.Restart();

        await w.Engine.TakeOverDirectEcoAsync(Ct);

        Assert.Equal("emergency", w.Flag.Mode);
    }

    [Fact]
    public async Task TakeOver_BeforeTheFirstPoll_EcoHeld()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        w.DirectEco();
        w.Restart();

        await w.Engine.TakeOverDirectEcoAsync(Ct);

        Assert.Equal((Saver, CapWatts, "eco", false), (w.Plan, w.Watts, w.Flag.Mode, w.Flag.Owes));
    }

    [Fact]
    public async Task DirectOff_WhileTheServiceWasDown_ReleasesTheSelection()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await EcoAsync(w);
        w.Clock.Now = w.Clock.Now.AddSeconds(-5);   // the off below is later than the eco on the world's clock
        Assert.Equal(0, w.Switch("off").Code);
        w.Restart();

        await w.StepAsync(mains: true);

        Assert.Equal((Balanced, DefaultWatts, "normal"), (w.Plan, w.Watts, w.Flag.Mode));
    }

    [Fact]
    public async Task EcoUntil_AfterADirectOff_IsNotReleasedByIt()
    {
        using var w = new ManualEcoWorld();
        Assert.Equal(0, w.Switch("on").Code);
        Assert.Equal(0, w.Switch("off").Code);
        w.Clock.Now = w.Clock.Now.AddMinutes(1);
        await w.StepAsync(mains: true);
        await EcoAsync(w);

        await w.StepAsync(mains: true);

        Assert.Equal("eco", w.Flag.Mode);
    }

    [Fact]
    public async Task Debt_NoBroker_TheSwitchPaysTheGpu()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        w.DirectEco();
        w.Broker.Refuses = true;
        Pass(w);

        await w.StepAsync(mains: true);

        Assert.Equal((DefaultWatts, false), (w.Watts, w.Flag.Owes));
    }

    [Fact]
    public async Task Debt_NothingCanPayTheGpu_StaysOwedAndIsPaidLater()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        w.DirectEco();
        w.Broker.Refuses = true;
        string tool = Path.Combine(w.Sim, "nvidia-smi.cmd");
        string works = await File.ReadAllTextAsync(tool, Ct);
        await File.WriteAllTextAsync(tool, "@exit /b 9", Ct);
        Pass(w);
        await w.StepAsync(mains: true);
        Assert.Equal((300d, "normal"), (w.Flag.PrevGpuLimitW, w.Flag.Mode));

        await File.WriteAllTextAsync(tool, works, Ct);
        w.Clock.Now = w.Clock.Now.AddMinutes(6);
        await w.StepAsync(mains: true);

        Assert.Equal((DefaultWatts, false), (w.Watts, w.Flag.Owes));
    }

    [Fact]
    public async Task FlagWrite_DirectEcoTypedMeanwhile_NotWrittenOver()
    {
        using var w = new ManualEcoWorld();
        w.DirectEco();
        string typed = w.FlagText;

        string answer = await ManualEcoWriter.New(w).WriteAsync(new FlagWordWrite(FlagWord.Normal), Ct);

        Assert.Equal((IFlagWordWriter.ManualEcoTyped, typed), (answer, w.FlagText));
    }

    [Fact]
    public async Task Settle_FlagChangedMeanwhile_NothingWritten()
    {
        using var w = new ManualEcoWorld();
        var writer = ManualEcoWriter.New(w);
        w.DirectEco();
        var seen = await writer.ReadAsync(Ct);
        Assert.Equal(0, w.Switch("off").Code);
        string off = w.FlagText;

        string why = await writer.SettleAsync(seen!, DebtStep.Drop, DebtStep.Drop, Ct);

        Assert.Contains("changed meanwhile", why, StringComparison.Ordinal);
        Assert.Equal(off, w.FlagText);
    }

    [Fact]
    public async Task DryRun_DirectEcoInTheFlag_LeftAsItIs()
    {
        using var w = new ManualEcoWorld();
        w.DirectEco();
        string typed = w.FlagText;
        w.Config.DryRun = true;
        w.Restart();

        await w.StepAsync(mains: true);

        Assert.Equal((typed, true), (w.FlagText, w.EndTask));
    }

    [Fact]
    public async Task Battery_WrittenDuringTheServicesEco_KeepsItTheServices()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await EcoAsync(w);

        Assert.Equal(0, w.Switch("battery", "-Soc", "80", "-Level", "ok", "-Mains", "on", "-Source", "station").Code);

        Assert.Equal(("station", (DateTimeOffset?)null), (w.Flag.By, w.Flag.DirectEcoUntil));
    }

    [Fact]
    public async Task EndTimer_AtTheEnd_EndsEcoWithNoPoll()
    {
        string dir = Directory.CreateTempSubdirectory("bw-manual-eco-timer-").FullName;
        try
        {
            var clock = new TimerClock(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
            var flag = new FakeFlagWriter();
            using var engine = new ModesEngine(new StationConfig { DataDir = dir }, new ModuleRegistry([new FakeModule(BuiltInModes.PowerPlanType, new FakeMachine())]), new ModesStore(dir),
                new ModeJournal(Path.Combine(dir, ModeJournal.FileName)), flag, clock, _ => { });
            engine.Start(clock.Now.AddDays(-1));
            await engine.EcoUntilAsync(clock.Now.AddMinutes(30), Ct);
            Assert.Equal(TimeSpan.FromMinutes(30), clock.Due);

            clock.Now = clock.Now.AddMinutes(30);
            clock.Fire!();
            await engine.SelectAsync("auto", Ct);   // the gate: the timer's pass came first, or this one decides the same

            Assert.Equal([FlagWord.Eco, FlagWord.Normal], flag.Written);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>A clock whose timer fires when the test says so.</summary>
    private sealed class TimerClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public TimeSpan? Due { get; private set; }
        public Action? Fire { get; private set; }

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

    [Fact]
    public void Decide_PastTheEnd_AutoWithItsLastPick()
    {
        var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        var s = BuiltInModes.Defaults(180, 180) with { Selection = Selection.Auto.Held(BuiltInModes.Eco, now, now.AddHours(-1)) with { AutoModeId = BuiltInModes.Max } };

        var d = ModeSelector.Decide(s, new SelectorInput(null, null, null, null, now));

        Assert.Equal((BuiltInModes.Max, SelectionKind.Auto), (d.ModeId, d.Selection.Kind));
        Assert.Null(d.Selection.Until);
    }

    [Fact]
    public void Decide_BeforeTheEnd_ReasonNamesIt()
    {
        var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        var s = BuiltInModes.Defaults(180, 180) with { Selection = Selection.Auto.Held(BuiltInModes.Eco, now.AddMinutes(30), now) };

        var d = ModeSelector.Decide(s, new SelectorInput(null, null, null, null, now));

        Assert.Equal((BuiltInModes.Eco, "manual until " + now.AddMinutes(30).ToString("HH:mm", CultureInfo.InvariantCulture)), (d.ModeId, d.Reason));
    }
}
