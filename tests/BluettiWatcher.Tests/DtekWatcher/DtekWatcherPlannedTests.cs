using BluettiWatcher.DtekWatcher;
using static BluettiWatcher.Tests.DtekWatcher.Dx;

namespace BluettiWatcher.Tests.DtekWatcher;

/// <summary>/api/now <c>planned</c>: the shown queues' planned-off intervals over 30 days (design.md §11 rule 12).</summary>
public sealed class DtekWatcherPlannedTests
{
    private static DtekView View(DtekSnapshot snap, DtekConfig config) => DtekOutlook.Compute(config, snap, false, null, new ManualClock(At("2026-10-07 12:00")), Kyiv);

    // design.md §11 DTEK module, rule 12
    [Fact]
    public void Planned_holds_the_shown_queues_off_intervals_of_30_days_merged_and_sorted()
    {
        var snap = new DtekSnapshot
        {
            Schedule = TwoDays(),   // 07.10 A 17-21, B 22-24; 08.10 A 08-12, B 00-02 and 13-15; C not shown
            History =
            [
                Day("2026-09-06", ("A", "24:0")),                               // ends 07.09 00:00: over 30 days ago
                Day("2026-09-07", ("A", "24:0")),                               // ends 08.09 00:00: inside the 30 days
                Day("2026-10-05", ("A", "11-12:0"), ("B", "12-13:0"), ("C", "1-24:0")),   // A and B overlap: one interval
                Day("2026-10-06", ("A", "24:0")),
                Day("2026-10-07", ("A", "1-2:0")),                              // replaced by the schedule in use's 07.10
            ],
        };
        var v = View(snap, Config(queues: ["A", "B"]));
        Assert.Equal(
        [
            new DtekInterval(At("2026-09-07 23:00"), At("2026-09-08 00:00"), ["A"]),
            new DtekInterval(At("2026-10-05 10:00"), At("2026-10-05 13:00"), ["A", "B"]),
            new DtekInterval(At("2026-10-06 23:00"), At("2026-10-07 00:00"), ["A"]),
            new DtekInterval(At("2026-10-07 17:00"), At("2026-10-07 21:00"), ["A"]),
            new DtekInterval(At("2026-10-07 22:00"), At("2026-10-08 02:00"), ["B"]),   // touching across midnight
            new DtekInterval(At("2026-10-08 08:00"), At("2026-10-08 12:00"), ["A"]),
            new DtekInterval(At("2026-10-08 13:00"), At("2026-10-08 15:00"), ["B"]),
        ], v.Planned);
        // a followed queue is the one shown: its intervals only
        Assert.Equal([At("2026-09-07 23:00"), At("2026-10-05 10:00"), At("2026-10-06 23:00"), At("2026-10-07 17:00"), At("2026-10-08 08:00")],
            View(snap, Config(group: "A", queues: ["A", "B"])).Planned.Select(p => p.Start));
        // no history and no schedule: none; the module off: none
        Assert.Empty(View(new DtekSnapshot(), Config(queues: ["A"])).Planned);
        Assert.Empty(View(snap, new DtekConfig { Queues = ["A"] }).Planned);
    }
}
