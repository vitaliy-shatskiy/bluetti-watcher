namespace BluettiWatcher.DtekWatcher;

/// <summary>A cut still running: its start, and whether the reading before it was on mains (else the start is unknown).</summary>
internal sealed class DtekOpenCut
{
    public DateTimeOffset Start { get; set; }
    public bool StartKnown { get; set; }
    /// <summary>The house's queues of the schedule held when the cut began: what the finished cut is compared with.</summary>
    public DtekSchedule? Held { get; set; }
    /// <summary>Schedules taken in during this cut that moved a shown queue's planned windows.</summary>
    public int PlanChanges { get; set; }

    /// <summary>The count's bound: a value past it stays at it.</summary>
    public const int MaxPlanChanges = 999;
}
