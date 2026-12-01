using static BluettiWatcher.Tests.Modes.ManualEcoWorld;

namespace BluettiWatcher.Tests.Modes;

/// <summary>A service start over a flag a direct eco wrote (the service was down, or an upgrade found it): taken over, its debt paid.</summary>
[Trait("Category", "Integration")]
public sealed class ManualEcoAdoptionTests
{
    [Fact]
    public async Task Start_ManualEcoInTheFlag_HoldsItToItsEndWithOneOwner()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        w.DirectEco();
        string until = w.Flag.Until;
        w.Restart();

        await w.StepAsync(mains: true);

        Assert.Equal((Saver, CapWatts, "eco", until), (w.Plan, w.Watts, w.Flag.Mode, w.Flag.Until));
        Assert.Equal(("", (double?)null, false), (w.Flag.PrevPlan, w.Flag.PrevGpuLimitW, w.EndTask));
    }

    [Fact]
    public async Task Start_InACutAfterADirectEcoEndedThere_EcoInForceAgain()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: false);
        w.DirectEco();
        w.PassTheEnd();
        Assert.Equal((High, "normal"), (w.Plan, w.Flag.Mode));   // the end task's return, no service to ask
        w.Restart();

        await w.StepAsync(mains: false);

        Assert.Equal((Saver, CapWatts, "eco"), (w.Plan, w.Watts, w.Flag.Mode));
        await w.StepAsync(mains: true);
        Assert.Equal((Balanced, DefaultWatts, "normal"), (w.Plan, w.Watts, w.Flag.Mode));
    }

    [Theory]
    [InlineData(true, Balanced, DefaultWatts, "normal")]
    [InlineData(false, Saver, CapWatts, "eco")]
    public async Task Start_DirectEcoEndedByItsTaskWhileDown_RightModeOnTheFirstPoll(bool mains, string plan, string watts, string mode)
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains);
        w.DirectEco();
        w.PassTheEnd();
        w.Restart();

        await w.StepAsync(mains);

        Assert.Equal((plan, watts, mode, false), (w.Plan, w.Watts, w.Flag.Mode, w.Flag.Owes));
    }

    [Theory]
    [InlineData(true, Balanced, DefaultWatts, "normal")]
    [InlineData(false, Saver, CapWatts, "eco")]
    public async Task Start_ServicesEcoEndedByTheCommandWhileDown_RightModeOnTheFirstPoll(bool mains, string plan, string watts, string mode)
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains);
        Assert.Equal((0, ""), await w.Engine.EcoUntilAsync(w.Clock.Now.AddMinutes(30), TestContext.Current.CancellationToken));
        w.Clock.Now = w.Clock.Now.AddMinutes(31);
        Assert.Equal(0, w.Switch("end").Code);   // no service answers
        w.Restart();

        await w.StepAsync(mains);

        Assert.Equal((plan, watts, mode), (w.Plan, w.Watts, w.Flag.Mode));
    }

    [Fact]
    public async Task Start_DebtOfAnEcoThatEnded_IsPaidAndTheEndTaskGone()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        w.DirectEco();
        w.Clock.Now = w.Clock.Now.AddMinutes(31);   // the end task never ran: the PC slept, or the user was logged off
        w.Restart();

        await w.StepAsync(mains: true);

        Assert.Equal((Balanced, DefaultWatts, "normal"), (w.Plan, w.Watts, w.Flag.Mode));
        Assert.Equal(("", (double?)null, false), (w.Flag.PrevPlan, w.Flag.PrevGpuLimitW, w.EndTask));
    }
}
