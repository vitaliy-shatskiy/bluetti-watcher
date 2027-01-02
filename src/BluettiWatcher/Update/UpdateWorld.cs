using BluettiWatcher.Decision;

namespace BluettiWatcher.Update;

/// <summary>What the update rules look at beside their own state.</summary>
internal sealed record UpdateWorld
{
    public required DateTimeOffset Now { get; init; }
    /// <summary>Time since the service started, by a clock no wall clock step moves.</summary>
    public required TimeSpan Uptime { get; init; }
    public required Version Running { get; init; }
    /// <summary>False with <c>updateCheck</c> off and in a dry run: nothing is asked, offered or installed.</summary>
    public bool Enabled { get; init; } = true;
    /// <summary>The mains at the last accepted reading, and that reading's age (null: none yet).</summary>
    public Grid Mains { get; init; }
    public TimeSpan? ReadingAge { get; init; }
    /// <summary><c>maxGapSec</c>: an older reading says nothing about the mains now.</summary>
    public required TimeSpan MaxGap { get; init; }
    /// <summary>No station chosen: nothing reads the mains, and the automatic installation does not ask for it.</summary>
    public bool SourcesOff { get; init; }
    /// <summary>The start of the planned outage that is on or comes next; null when none is known.</summary>
    public DateTimeOffset? OutageStart { get; init; }
    /// <summary>Why this installation cannot update itself at all (another folder, no right over its own task).</summary>
    public PageNote? Blocked { get; init; }
    /// <summary>The state's latest release is this pass's own signed answer, not a saved one.</summary>
    public bool JustAsked { get; init; }
}
