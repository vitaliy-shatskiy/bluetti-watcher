namespace BluettiWatcher.DtekWatcher;

/// <summary>One read of the dataset. NotModified = the host says the answer last taken in still stands.</summary>
internal sealed record DtekDatasetResult(DtekStatus Status, DtekSchedule? Schedule, string? ETag, bool NotModified, string Detail);
