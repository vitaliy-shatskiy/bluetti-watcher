namespace BluettiWatcher.DtekWatcher;

/// <summary>One read of the dataset. NotModified = the host says the answer last taken in still stands.</summary>
internal sealed record DtekDatasetResult(DtekStatus Status, DtekSchedule? Schedule, string? ETag, bool NotModified, string Detail)
{
    /// <summary>When the dataset's own collector last checked the region with success, changed or not (design.md §11 rule 16); null = not known.</summary>
    public DateTimeOffset? CheckedAt { get; init; }
    /// <summary>Why <see cref="CheckedAt"/> could not be read where one is expected; "" = nothing wrong.</summary>
    public string CheckProblem { get; init; } = "";
    /// <summary>Emergency outages are announced and the schedules are not in force; null = the source cannot tell whether they are (design.md §11 rule 34).</summary>
    public bool? Emergency { get; init; } = false;
    /// <summary>For an answer with no schedule to take in: when <see cref="Emergency"/> was collected; null = nothing was read of it.</summary>
    public DateTimeOffset? AnnouncedAt { get; init; }
}
