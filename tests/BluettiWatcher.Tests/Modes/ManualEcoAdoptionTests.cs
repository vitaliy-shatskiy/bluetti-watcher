using static BluettiWatcher.Tests.Modes.ManualEcoWorld;

namespace BluettiWatcher.Tests.Modes;

/// <summary>A service start over a flag a direct eco wrote (the service was down, or an upgrade found it): taken over, its debt paid.</summary>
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
