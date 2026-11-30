namespace BluettiWatcher.DtekWatcher;

/// <summary>One shown queue: its off-windows today and tomorrow as text.</summary>
internal sealed record DtekQueueDays(string Queue, string Today, string Tomorrow)
{
    /// <summary>The planned-off intervals of today and tomorrow with where each came from.</summary>
    public IReadOnlyList<DtekInterval> Intervals { get; init; } = [];

    /// <summary>The texts only: the intervals say the same in times (a value compare stays a value compare).</summary>
    public bool Equals(DtekQueueDays? other) => other is not null && string.Equals(Queue, other.Queue, StringComparison.Ordinal) && string.Equals(Today, other.Today, StringComparison.Ordinal) && string.Equals(Tomorrow, other.Tomorrow, StringComparison.Ordinal);
    public override int GetHashCode() => HashCode.Combine(Queue, Today, Tomorrow);
}
