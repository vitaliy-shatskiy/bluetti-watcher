using BluettiWatcher.Modes;
using static BluettiWatcher.Tests.Modes.ManualEcoWorld;

namespace BluettiWatcher.Tests.Modes;

/// <summary>The manual eco's edges: clock steps, an end far ahead, a clock change, a refused or unsaved change after a take-over, a slow settle.</summary>
[Trait("Category", "Integration")]
public sealed class ManualEcoEdgeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task EcoAsync(ManualEcoWorld w) => Assert.Equal((0, ""), await w.Engine.EcoUntilAsync(w.Clock.Now.AddMinutes(30), Ct));

    /// <summary>modes.json as a newer build wrote it: read, never written by this one.</summary>
    private static async Task NewerSettingsAsync(ManualEcoWorld w)
    {
        string file = Path.Combine(w.Config.DataDir, ModesStore.FileName);
        string text = await File.ReadAllTextAsync(file, Ct);
        string newer = text.Replace("\"version\":1", "\"version\":99", StringComparison.Ordinal);
        Assert.NotEqual(text, newer);
        await File.WriteAllTextAsync(file, newer, Ct);
        w.Restart();
        await w.StepAsync(mains: true);
    }

    [Fact]
    public async Task Start_ClockSteppedBack60Days_EcoDroppedAndTheStartGoesOn()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await EcoAsync(w);
        w.Clock.Now = w.Clock.Now.AddDays(-60);

        w.Restart();
        await w.StepAsync(mains: true);

        Assert.False(w.Engine.Settings.Selection.TimedEco);
        Assert.Equal((Balanced, DefaultWatts, "normal"), (w.Plan, w.Watts, w.Flag.Mode));
    }

    [Fact]
    public async Task Poll_DirectEcoEndingAYearAhead_DroppedItsDebtPaidAndStartsGoOn()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        w.DirectEco();
        w.Clock.Now = w.Clock.Now.AddYears(-1);

        await w.StepAsync(mains: true);

        Assert.False(w.Engine.Settings.Selection.TimedEco);
        Assert.Equal((Balanced, DefaultWatts, "normal", false), (w.Plan, w.Watts, w.Flag.Mode, w.Flag.Owes));
        // Never held, not even for one pass: the log says dropped, not taken over.
        Assert.Contains(w.Log, l => l.Contains("is dropped", StringComparison.Ordinal));
        Assert.DoesNotContain(w.Log, l => l.Contains("is taken over", StringComparison.Ordinal));
        w.Restart();
        await w.StepAsync(mains: true);
        Assert.Equal("normal", w.Flag.Mode);
    }

    [Fact]
    public async Task Select_RefusedAfterATakeOver_EcoStillApplied()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        w.DirectEco();
        w.Plan = Balanced;   // what the taken-over eco is to put right

        Assert.Equal(404, (await w.Engine.SelectAsync("no-such-mode", Ct)).Status);

        Assert.Equal((Saver, CapWatts, "eco"), (w.Plan, w.Watts, w.Flag.Mode));
    }

    [Fact]
    public async Task SetAutoHibernate_NotSavedAfterATakeOver_EcoStillApplied()
    {
        using var w = new ManualEcoWorld();
        await NewerSettingsAsync(w);
        w.DirectEco();
        w.Plan = Balanced;

        Assert.Equal(409, (await w.Engine.SetAutoHibernateAsync(false, Ct)).Status);

        Assert.Equal((Saver, "eco"), (w.Plan, w.Flag.Mode));   // the defaults in use cap no GPU
    }

    [Fact]
    public async Task SetAutoHibernate_SaveFailsAfterATakeOver_EcoStillApplied()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        w.DirectEco();
        w.Plan = Balanced;
        string file = Path.Combine(w.Config.DataDir, ModesStore.FileName);
        File.SetAttributes(file, FileAttributes.ReadOnly);

        int status = (await w.Engine.SetAutoHibernateAsync(false, Ct)).Status;
        File.SetAttributes(file, FileAttributes.Normal);

        Assert.Equal(500, status);
        Assert.Equal((Saver, CapWatts, "eco"), (w.Plan, w.Watts, w.Flag.Mode));
    }

    [Fact]
    public async Task ReleaseEco_SettingsOfANewerBuild_ReleasedInMemoryAndApplied()
    {
        using var w = new ManualEcoWorld();
        await NewerSettingsAsync(w);
        w.DirectEco();
        await w.StepAsync(mains: true);
        Assert.True(w.Engine.Settings.Selection.TimedEco);

        Assert.Equal((0, ""), await w.Engine.ReleaseEcoAsync(null, Ct));

        Assert.Equal((Balanced, "normal"), (w.Plan, w.Flag.Mode));
    }

    [Fact]
    public async Task ReleaseEco_SaveFails_ReleasedInMemoryAndApplied()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await EcoAsync(w);
        string file = Path.Combine(w.Config.DataDir, ModesStore.FileName);
        File.SetAttributes(file, FileAttributes.ReadOnly);

        var answer = await w.Engine.ReleaseEcoAsync(null, Ct);
        File.SetAttributes(file, FileAttributes.Normal);

        Assert.Equal((0, ""), answer);
        Assert.Equal((Balanced, DefaultWatts, "normal"), (w.Plan, w.Watts, w.Flag.Mode));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectOff_StampedBeforeTheEcoByAClockStep_StillReleasesIt(bool restart)
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await EcoAsync(w);
        w.Clock.Now = w.Clock.Now.AddHours(-1);
        Assert.Equal(0, w.Switch("off").Code);
        if (restart) w.Restart();

        await w.StepAsync(mains: true);

        Assert.False(w.Engine.Settings.Selection.TimedEco);
        Assert.Equal((Balanced, "normal"), (w.Plan, w.Flag.Mode));
    }

    [Fact]
    public async Task Start_OffOfBeforeTheEcoStillInTheFlag_EcoKept()
    {
        using var w = new ManualEcoWorld();
        Assert.Equal((0, 0), (w.Switch("on").Code, w.Switch("off").Code));
        string off = w.FlagText;
        await w.StepAsync(mains: true);
        await EcoAsync(w);
        await File.WriteAllTextAsync(w.Config.FlagFile, off, Ct);   // the service died between the saved choice and its flag write
        w.Restart();

        await w.StepAsync(mains: true);

        Assert.Equal((true, "eco"), (w.Engine.Settings.Selection.TimedEco, w.Flag.Mode));
    }

    [Fact]
    public async Task TakeOver_DebtPaid_ALaterHandChangeIsLeft()
    {
        using var w = new ManualEcoWorld(normalSetsPlan: false);
        await w.StepAsync(mains: true);
        w.DirectEco();
        w.Clock.Now = w.Clock.Now.AddMinutes(31);
        await w.StepAsync(mains: true);
        Assert.Equal((DefaultWatts, false), (w.Watts, w.Flag.Owes));
        (w.Watts, w.Plan) = ("250", Saver);

        await w.StepAsync(mains: true);
        w.Restart();
        await w.StepAsync(mains: true);

        Assert.Equal(("250", Saver), (w.Watts, w.Plan));
    }

    [Fact]
    public async Task Settle_ASlowTool_IsOverBeforeEcoIsApplied()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await w.StepAsync(mains: false);   // Eco owns the plan; a hand change below makes the debt the switch's to pay
        w.Plan = High;
        w.DirectEco();
        w.Plan = Balanced;
        string tool = Path.Combine(w.Sim, "powercfg.cmd");
        string works = await File.ReadAllTextAsync(tool, Ct);
        await File.WriteAllTextAsync(tool, works.Replace(":set\r\n", ":set\r\nping -n 4 127.0.0.1 >nul\r\n", StringComparison.Ordinal).Replace(":set\n", ":set\nping -n 4 127.0.0.1 >nul\n", StringComparison.Ordinal), Ct);
        w.Config.PowerModeTimeoutSec = 1;

        await w.StepAsync(mains: false);
        string applied = w.Plan;
        // The flag's lock is the settling thread's until it is done.
        Assert.Equal(0, w.Switch("battery", "-Soc", "80", "-Level", "ok", "-Mains", "off", "-Source", "station").Code);

        Assert.Equal((applied, false), (w.Plan, w.Flag.Owes));
    }

    [Fact]
    public async Task Poll_HalfWrittenFlag_GoesOnAndTheNextChangeWritesAWholeOne()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        w.DirectEco();
        await File.WriteAllTextAsync(w.Config.FlagFile, w.FlagText[..40], Ct);

        await w.StepAsync(mains: true);
        await EcoAsync(w);

        Assert.Equal((Saver, "eco", "station"), (w.Plan, w.Flag.Mode, w.Flag.By));
    }

    [Theory]
    [InlineData("2026-10-25T03:10:00+03:00", "03:30", "2026-10-25T03:30:00+03:00")]   // both 03:30s of the night are ahead: the nearer
    [InlineData("2026-10-25T03:40:00+03:00", "03:30", "2026-10-25T03:30:00+02:00")]   // the first one is past: the second
    [InlineData("2026-10-24T10:01:00+03:00", "10:00", "2026-10-25T10:00:00+02:00")]   // the 25-hour day
    [InlineData("2026-03-29T02:50:00+02:00", "03:30", "2026-03-29T04:30:00+03:00")]   // a wall time that night skips
    [InlineData("2026-12-01T23:59:30+02:00", "24:00", "2026-12-02T00:00:00+02:00")]
    [InlineData("2026-12-02T00:00:00+02:00", "00:00", "2026-12-03T00:00:00+02:00")]
    public async Task Eco_UntilAcrossAClockChangeOrMidnight_TakenOverToThatInstant(string now, string until, string expected)
    {
        using var w = new ManualEcoWorld(start: DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture));
        w.Env["POWER_MODE_TZ"] = "Europe/Kyiv";
        await w.StepAsync(mains: true);

        var (code, output) = w.Switch("eco", "-Until", until);
        Assert.True(code == 0, output);
        await w.StepAsync(mains: true);

        var end = DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal((end.UtcDateTime, true), (w.Flag.UntilAt?.UtcDateTime, w.Engine.Settings.Selection.TimedEco));
    }
}
