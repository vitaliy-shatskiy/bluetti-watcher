namespace BluettiWatcher.DtekWatcher;

/// <summary>A cut the service saw from its first reading off mains to the first reading back on.</summary>
internal sealed record DtekCut(DateTimeOffset Start, DateTimeOffset End);
