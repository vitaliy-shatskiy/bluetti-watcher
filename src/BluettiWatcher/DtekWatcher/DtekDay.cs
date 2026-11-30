namespace BluettiWatcher.DtekWatcher;

/// <summary>
/// One day of a schedule. Each queue is 24 characters, one per hour cell (hour N = (N-1):00 to N:00):
/// <c>1</c> yes, <c>0</c> no, <c>f</c> first, <c>s</c> second, <c>m</c> maybe, <c>a</c> mfirst, <c>b</c> msecond,
/// <c>?</c> anything else (unknown, never guessed).
/// </summary>
internal sealed class DtekDay
{
    /// <summary>The day's start, Unix seconds (Kyiv midnight).</summary>
    public long Start { get; set; }
    public Dictionary<string, string> Queues { get; set; } = new(StringComparer.Ordinal);
}
