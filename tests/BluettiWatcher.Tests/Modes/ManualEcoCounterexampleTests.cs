using BluettiWatcher.Modes;
using BluettiWatcher.Modes.Modules;
using static BluettiWatcher.Tests.Modes.ManualEcoWorld;

namespace BluettiWatcher.Tests.Modes;

/// <summary>
/// The sequences in which a manual eco written past the engine (an old command line, the service cut off) left the machine
/// wrong: after the engine's next poll one writer owns the plan, the GPU limit and the flag.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ManualEcoCounterexampleTests
{
    [Fact]
    public async Task ManualEco_OverlapsACut_GpuLimitReturnsAfterItsEnd()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        w.DirectEco();
        await w.StepAsync(mains: false);
        await w.StepAsync(mains: true);

        w.PassTheEnd();
        await w.StepAsync(mains: true);

        Assert.Equal((DefaultWatts, Balanced, "normal"), (w.Watts, w.Plan, w.Flag.Mode));
    }

    [Fact]
    public async Task ManualEco_BetweenServiceStartAndFirstPoll_EcoHoldsThenPlanReturns()
    {
        using var w = new ManualEcoWorld(plan: High);
        await w.StepAsync(mains: true);   // the engine writes Balanced and owns it
        w.Restart();
        w.DirectEco();

        await w.StepAsync(mains: true);
        string whileOn = w.Plan;
        w.PassTheEnd();
        await w.StepAsync(mains: true);

        Assert.Equal((Saver, DefaultWatts, Balanced, "normal"), (whileOn, w.Watts, w.Plan, w.Flag.Mode));
    }

    [Fact]
    public async Task ManualEco_EndsInsideACut_FlagStaysEco()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        w.DirectEco();
        await w.StepAsync(mains: false);

        w.PassTheEnd();
        await w.StepAsync(mains: false);

        Assert.Equal("eco", w.Flag.Mode);
    }

    [Fact]
    public async Task ManualEco_TypedInACutEndsInIt_PlanAndCapStay()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await w.StepAsync(mains: false);
        w.DirectEco();
        await w.StepAsync(mains: false);

        w.PassTheEnd();
        await w.StepAsync(mains: false);

        Assert.Equal((Saver, CapWatts), (w.Plan, w.Watts));
    }

    [Fact]
    public async Task ManualEco_OnMainsWithNoOwnedPlan_NextPollLeavesItInForce()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        w.DirectEco();

        await w.StepAsync(mains: true);

        Assert.Equal((Saver, CapWatts, "eco"), (w.Plan, w.Watts, w.Flag.Mode));
    }

    [Fact]
    public async Task ManualEco_OverTheEnginesEco_OneRestoreOwnerPerSetting()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        await w.StepAsync(mains: false);
        w.DirectEco();

        await w.StepAsync(mains: false);

        Assert.Equal(("", (double?)null), (w.Flag.PrevPlan, w.Flag.PrevGpuLimitW));
    }

    [Fact]
    public async Task ManualEco_ThenThePoll_BaselineIsNeverEcosOwnPlan()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        w.DirectEco();

        await w.StepAsync(mains: true);

        Assert.DoesNotContain(w.Engine.Journal(0), r => r.Kind == JournalKind.Prepared && r.Key == PowerPlanModule.ActivePlanKey && r.Before?.ToString() == Saver);
    }

    [Theory]
    [InlineData("previous", Balanced)]
    [InlineData("high", High)]
    public async Task ManualEco_NormalWithoutAPlanAction_ConfiguredReturnPlanIsBack(string returnPlan, string expected)
    {
        using var w = new ManualEcoWorld(normalSetsPlan: false, plan: Balanced);
        await File.WriteAllTextAsync(Path.Combine(w.MakeFlagFolder(), "power-mode.config.json"), $$"""{ "returnPlan": "{{returnPlan}}" }""", TestContext.Current.CancellationToken);
        await w.StepAsync(mains: true);
        w.DirectEco();
        await w.StepAsync(mains: false);
        await w.StepAsync(mains: true);

        w.PassTheEnd();
        await w.StepAsync(mains: true);

        Assert.Equal((DefaultWatts, expected), (w.Watts, w.Plan));
    }
}
