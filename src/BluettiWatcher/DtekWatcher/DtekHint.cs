namespace BluettiWatcher.DtekWatcher;

/// <summary>
/// The manual queue as a hint (design.md §11 rule 20): the config value it is about, the cuts in a row that contradicted it for one
/// other queue, and the queue that refuted it. A hint about another config value is a fresh one.
/// </summary>
internal sealed class DtekHint
{
    /// <summary><c>dtekWatcher.group</c> as it was when this was counted.</summary>
    public string Group { get; set; } = "";
    public string? Candidate { get; set; }
    public int Count { get; set; }
    /// <summary>The queue two cuts in a row followed instead; null while the manual queue stands.</summary>
    public string? RefutedBy { get; set; }

    /// <summary>The saved hint when it is about <paramref name="group"/>, else a fresh one.</summary>
    public static DtekHint For(DtekHint? saved, string? group) =>
        group is not null && saved is not null && string.Equals(saved.Group, group, StringComparison.Ordinal) ? saved : new DtekHint { Group = group ?? "" };

    /// <summary>A saved hint as one the search can take, or a fresh one: bounded names, a count that fits its candidate.</summary>
    public static DtekHint Sound(DtekHint? h)
    {
        if (h is null || h.Group is null || (h.Group.Length > 0 && !DtekSnapshot.SoundSet(h.Group))) return new DtekHint();
        if (h.RefutedBy is { } by) return by.Length is > 0 and <= DtekSnapshot.MaxName ? new DtekHint { Group = h.Group, RefutedBy = by } : new DtekHint();
        bool counted = h.Candidate is { } running ? running.Length is > 0 and <= DtekSnapshot.MaxName && h.Count is > 0 and < DtekMatcher.Needed : h.Count == 0;
        return counted ? h : new DtekHint();
    }
}
