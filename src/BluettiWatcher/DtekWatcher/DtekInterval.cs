namespace BluettiWatcher.DtekWatcher;

/// <summary>A planned-off interval and the queues it came from (for a set, the members whose windows make it up).</summary>
internal sealed record DtekInterval(DateTimeOffset Start, DateTimeOffset End, IReadOnlyList<string> Queues)
{
    public bool Equals(DtekInterval? other) => other is not null && Start == other.Start && End == other.End && Queues.SequenceEqual(other.Queues, StringComparer.Ordinal);
    public override int GetHashCode() => HashCode.Combine(Start, End, Queues.Count);
}
