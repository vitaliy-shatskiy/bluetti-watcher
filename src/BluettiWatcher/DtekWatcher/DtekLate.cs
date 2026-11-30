namespace BluettiWatcher.DtekWatcher;

/// <summary>
/// One finished real cut against the planned window it belonged to (design.md §11 rule 25): actual minus planned, in minutes, against
/// the window as it stood when the cut ended and, when the schedule held at its start had one, the window seen then.
/// </summary>
internal sealed class DtekLate
{
    /// <summary>The cut as seen: first reading off mains, mains confirmed back.</summary>
    public DateTimeOffset Start { get; set; }
    public DateTimeOffset End { get; set; }
    public string Queue { get; set; } = "";
    /// <summary>The planned window's Kyiv date, DD.MM.YYYY.</summary>
    public string Date { get; set; } = "";
    public int StartDelta { get; set; }
    public int EndDelta { get; set; }
    public int? FirstStartDelta { get; set; }
    public int? FirstEndDelta { get; set; }
    /// <summary>The cut was read against a set of queues (<see cref="Queue"/> names them joined with +): the union of their windows.</summary>
    public bool Union { get; set; }

    /// <summary>Cuts kept; the oldest go first.</summary>
    public const int Kept = 60;
    /// <summary>A delta past two weeks is no lateness: such an entry is dropped on load.</summary>
    public const int MaxDelta = 14 * 24 * 60;

    private static bool Fits(int? d) => d is null or (>= -MaxDelta and <= MaxDelta);

    /// <summary>A saved list as one the page can take: entries out of bounds dropped, the last <see cref="Kept"/> only.</summary>
    public static List<DtekLate> Sound(List<DtekLate>? saved)
    {
        var list = (saved ?? []).Where(e => e is { Queue: { Length: > 0 } queue, Date: { Length: <= 10 } } && DtekSnapshot.SoundSet(queue) && e.End > e.Start
            && Fits(e.StartDelta) && Fits(e.EndDelta) && Fits(e.FirstStartDelta) && Fits(e.FirstEndDelta)).ToList();
        return list.Count > Kept ? list[^Kept..] : list;
    }
}
