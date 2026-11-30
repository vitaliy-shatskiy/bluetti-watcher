namespace BluettiWatcher.DtekWatcher;

/// <summary>The schedule in use: today and tomorrow, with the distributor's own update time and when it was collected.</summary>
internal sealed class DtekSchedule
{
    /// <summary>The distributor's own update time, as written ("07.10.2026 11:43").</summary>
    public string Update { get; set; } = "";
    /// <summary><see cref="Update"/> as a time; null when it cannot be read.</summary>
    public DateTimeOffset? UpdateAt { get; set; }
    /// <summary>When it was collected: the dataset's lastUpdated, or the moment the site was read.</summary>
    public DateTimeOffset CollectedAt { get; set; }
    /// <summary>"dataset", "endpoint" (a dataset URL answering format B, design.md §11 rule 14) or "site".</summary>
    public string Source { get; set; } = "";
    public List<DtekDay> Days { get; set; } = [];
}
