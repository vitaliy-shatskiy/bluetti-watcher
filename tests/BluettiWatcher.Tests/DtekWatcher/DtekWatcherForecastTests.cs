using BluettiWatcher.DtekWatcher;
using static BluettiWatcher.Tests.DtekWatcher.Dx;

namespace BluettiWatcher.Tests.DtekWatcher;

/// <summary><c>socAtReturn</c>: the charge expected at the planned return (design.md §11 rule 32).</summary>
public sealed class DtekWatcherForecastTests
{
    /// <summary>A cut at 18:00 in queue A's window 17:00-21:00: the return is 3 hours away.</summary>
    private static DtekView View(double? hoursLeft, double? soc, bool cut = true) =>
        DtekOutlook.Compute(Config(queues: ["A"]), new DtekSnapshot { Schedule = TwoDays(), DatasetCheckedAt = At("2026-10-07 18:00") }, cut, hoursLeft, new ManualClock(At("2026-10-07 18:00")), Kyiv, null, soc);

    // design.md §11 DTEK module, rules 11, 32
    [Theory]
    [InlineData(6.0, 80.0, "yes", 40)]      // half the time to empty is left at the return
    [InlineData(9.0, 50.0, "yes", 33)]      // 33.3: rounded down
    [InlineData(3.0, 80.0, "yes", 1)]       // lasts exactly until the return: at least 1
    [InlineData(2.0, 80.0, "no", 0)]
    [InlineData(6.0, 140.0, "yes", 50)]     // a charge over 100 is 100
    public void Soc_at_return_agrees_with_battery_lasts_or_is_null_when_an_input_is_unknown(double hoursLeft, double soc, string lasts, int atReturn)
    {
        var v = View(hoursLeft, soc);
        Assert.Equal((lasts, (int?)atReturn), (v.BatteryLasts, v.SocAtReturn));
        Assert.Equal(At("2026-10-07 21:00"), v.Return);
        // an unknown input: null, with the lasts answer it gives
        Assert.Equal(("unknown", (int?)null), (View(null, soc).BatteryLasts, View(null, soc).SocAtReturn));
        Assert.Equal((lasts, (int?)null), (View(hoursLeft, null).BatteryLasts, View(hoursLeft, null).SocAtReturn));
        Assert.Null(View(hoursLeft, double.NaN).SocAtReturn);
        // no cut: nothing to return from
        Assert.Equal(((string?)null, (int?)null), (View(hoursLeft, soc, cut: false).BatteryLasts, View(hoursLeft, soc, cut: false).SocAtReturn));
    }
}
