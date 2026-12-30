namespace BluettiWatcher.DtekWatcher;

/// <summary>What /api/now and the page say about the schedule (design.md §11 rule 14). Times are instants; texts are Kyiv wall time.</summary>
internal sealed record DtekView(
    string State, string Note, string Source, string Update, DateTimeOffset? CollectedAt, string DatasetState, string SiteState,
    IReadOnlyList<string> Queues, string QueuesSource, string? Queue, string QueueSource, string QueueOrigin, int QueueContradictions,
    DateTimeOffset? NextStart, DateTimeOffset? NextEnd, string? NextQueue, DateTimeOffset? Return,
    string OutageKind, string OutageStart, string OutageEnd, DateTimeOffset? OutageEndAt, string? BatteryLasts,
    string Today, string Tomorrow, IReadOnlyList<DtekQueueDays> Windows)
{
    /// <summary>When the schedule in use was last confirmed at its source: its collection, or a later check that found it unchanged (design.md §11 rule 16).</summary>
    public DateTimeOffset? CheckedAt { get; init; }
    /// <summary>The distributor announced emergency outages: the schedules are not in force; null = they may not be. Either way the plan gives no return (design.md §11 rule 34).</summary>
    public bool? Emergency { get; init; } = false;
    /// <summary>The distributor's own schedule page for a person to open; "" when the configured source does not tell which it is.</summary>
    public string SiteUrl { get; init; } = "";
    /// <summary>During a cut: the planned window it belonged to has ended and no window covers now (design.md §11 rule 24).</summary>
    public bool Overdue { get; init; }
    /// <summary>Whole minutes since that window's end while overdue, else null.</summary>
    public int? OverdueMin { get; init; }
    /// <summary>During a cut: the end of the planned window followed, passed or not; null outside a cut or with none.</summary>
    public DateTimeOffset? PlannedReturn { get; init; }
    /// <summary>During a cut: now plus the battery estimate down to the hibernate level at the current load; null when it is missing, zero or not a number.</summary>
    public DateTimeOffset? BatteryUntil { get; init; }
    /// <summary>During a cut: schedules taken in since it began that moved a shown queue's windows; 0 outside a cut.</summary>
    public int PlanChanges { get; init; }
    /// <summary>
    /// The start of the first planned window that starts after now, across the shown queues; null with none. Unlike
    /// <see cref="NextStart"/> it never is a running window's: the Auto rules' cutWithin reads it, so a window whose cut is
    /// over (mains back early) does not keep it at 0 minutes.
    /// </summary>
    public DateTimeOffset? UpcomingStart { get; init; }
    /// <summary>The median end delta of the recorded cuts, minutes (positive = back after the plan); null under 3 cuts.</summary>
    public int? LateBackMin { get; init; }
    /// <summary>Recorded cuts the median is taken over.</summary>
    public int LateCuts { get; init; }
    /// <summary>The members of <see cref="Queue"/>: a set's queues, the queue alone, none while no queue is followed.</summary>
    public IReadOnlyList<string> QueueSet { get; init; } = [];
    /// <summary>The queues the next planned outage came from (a set's members whose windows make it up).</summary>
    public IReadOnlyList<string> NextQueues { get; init; } = [];
    /// <summary>The planned-off intervals of the shown queues over the history and the schedule in use, ending after now minus 30 days, sorted, touching ones merged.</summary>
    public IReadOnlyList<DtekInterval> Planned { get; init; } = [];
    /// <summary>During a cut: the whole percent expected at the return, from the same hours left as <see cref="BatteryLasts"/>; null when an input is unknown.</summary>
    public int? SocAtReturn { get; init; }
    /// <summary>The notes <see cref="Note"/> joins, each with the code the page translates it by.</summary>
    public IReadOnlyList<PageNote> Notes { get; init; } = [];

    public static DtekView Off(PageNote? note = null) =>
        new("off", note?.Text ?? "", "", "", null, "off", "off", [], "", null, "", "", 0, null, null, null, null, "", "", "", null, null, "", "", []) { Notes = note is null ? [] : [note] };

    /// <summary>The module is on and cannot say anything: no schedule, and the note says why.</summary>
    public static DtekView Broken(PageNote note) => Off(note) with { State = "none" };
}
