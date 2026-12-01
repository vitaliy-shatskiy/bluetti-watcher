using BluettiWatcher.Modes;
using static BluettiWatcher.Tests.Modes.ManualEcoWorld;

namespace BluettiWatcher.Tests.Modes;

/// <summary>An emergency that arrives while a manual eco is being applied or ended is never written over; a lost one comes back, an off typed by hand stays.</summary>
[Trait("Category", "Integration")]
public sealed class ManualEcoEmergencyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Runs <paramref name="change"/>, types <paramref name="typed"/> while it applies the GPU limit, then lets it finish.</summary>
    private static async Task DuringAsync(ManualEcoWorld w, Func<Task<(int Status, string Error)>> change, params string[] typed)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        w.Broker.Hold = release.Task;
        var running = change();
        await w.Broker.Reached.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var (code, output) = w.Switch(typed);
        release.SetResult();
        await running;
        Assert.True(code == 0, output);
    }

    private static Task<(int Status, string Error)> EcoAsync(ManualEcoWorld w) => w.Engine.EcoUntilAsync(w.Clock.Now.AddMinutes(30), Ct);

    [Fact]
    public async Task EcoUntil_EmergencyByHandWhileItIsApplied_EmergencyStays()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);

        await DuringAsync(w, () => EcoAsync(w), "on");
        Assert.Equal("emergency", w.Flag.Mode);
        await w.StepAsync(mains: true);
        w.Restart();
        await w.StepAsync(mains: true);

        Assert.Equal("emergency", w.Flag.Mode);
    }

    [Fact]
    public async Task EcoUntil_StationEmergencyWhileItIsApplied_EmergencyStaysThenEco()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);

        await DuringAsync(w, () => EcoAsync(w), "on", "-Source", "station");
        w.Emergency = true;
        await w.StepAsync(mains: false);
        await w.StepAsync(mains: false);

        Assert.Equal("emergency", w.Flag.Mode);
        w.Emergency = false;
        await w.StepAsync(mains: true);
        Assert.Equal("eco", w.Flag.Mode);
    }

    [Fact]
    public async Task ReleaseEco_EmergencyByHandWhileItIsEnded_EmergencyStays()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        Assert.Equal((0, ""), await EcoAsync(w));

        await DuringAsync(w, () => w.Engine.ReleaseEcoAsync(null, Ct), "on");

        Assert.Equal(("emergency", Balanced, DefaultWatts), (w.Flag.Mode, w.Plan, w.Watts));
    }

    [Fact]
    public async Task ReleaseEco_OffTypedInAnEmergencyByHand_LiftsIt()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        Assert.Equal((0, ""), await EcoAsync(w));
        Assert.Equal(0, w.Switch("on").Code);

        Assert.Equal((0, ""), await w.Engine.ReleaseEcoAsync(null, Ct));

        Assert.Equal("normal", w.Flag.Mode);
    }

    [Fact]
    public async Task Step_StationEmergencyLostFromTheFlag_WrittenAgain()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        Assert.Equal((0, ""), await EcoAsync(w));   // its flag write came after the station's `on`, which is not run twice
        w.Emergency = true;

        await w.StepAsync(mains: false);

        Assert.Equal(("emergency", "station"), (w.Flag.Mode, w.Flag.Source));
        w.Emergency = false;
        await w.StepAsync(mains: true);
        Assert.Equal("eco", w.Flag.Mode);
    }

    [Fact]
    public async Task Step_OffTypedInAStationEmergency_Stays()
    {
        using var w = new ManualEcoWorld();
        await w.StepAsync(mains: true);
        Assert.Equal(0, w.Switch("on", "-Source", "station").Code);
        w.Emergency = true;
        await w.StepAsync(mains: false);
        Assert.Equal(0, w.Switch("off").Code);

        await w.StepAsync(mains: false);
        Assert.Equal(("normal", "manual"), (w.Flag.Mode, w.Flag.By));
        w.DirectEco();   // an older command line; the emergency was lifted by hand
        await w.StepAsync(mains: false);
        await w.StepAsync(mains: false);

        Assert.Equal("eco", w.Flag.Mode);
    }

    [Fact]
    public async Task FlagWrite_EmergencyAgainAgainstAnOffTypedMeanwhile_OffStays()
    {
        using var w = new ManualEcoWorld();
        Assert.Equal(0, w.Switch("on").Code);
        Assert.Equal(0, w.Switch("off").Code);

        Assert.Equal("", await ManualEcoWriter.New(w).WriteAsync(new FlagWordWrite(FlagWord.Emergency, Guard: FlagGuard.OnlyOverTheService), Ct));

        Assert.Equal(("normal", "manual"), (w.Flag.Mode, w.Flag.By));
    }
}
