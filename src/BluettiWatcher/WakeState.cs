namespace BluettiWatcher;

/// <summary>What the wake keeps on disk (meta key <c>wake</c>): whether the task was armed, for when, and the last hibernation.</summary>
internal sealed class WakeState
{
    public bool Armed { get; set; }
    public DateTimeOffset? WakeAt { get; set; }
    public DateTimeOffset? HibernatedAt { get; set; }
}
