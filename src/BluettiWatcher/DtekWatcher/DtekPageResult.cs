namespace BluettiWatcher.DtekWatcher;

internal sealed record DtekPageResult(DtekStatus Status, DtekSchedule? Schedule, string? Csrf, string Detail);
