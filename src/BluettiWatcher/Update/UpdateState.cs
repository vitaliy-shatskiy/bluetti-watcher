namespace BluettiWatcher.Update;

/// <summary>What <c>update-state.json</c> keeps. Times are wall clock; one in the future is repaired by <see cref="UpdatePolicy.Sane"/>.</summary>
internal sealed record UpdateState
{
    /// <summary>The automatic switch: off until the user turns it on.</summary>
    public bool Auto { get; init; }
    /// <summary>When update.json was last asked for, answered or not: saved before each request.</summary>
    public DateTimeOffset? TriedAt { get; init; }
    /// <summary>When an automatic installation last asked for it (<see cref="TriedAt"/> moves with it): a second pace of its own.</summary>
    public DateTimeOffset? InstallTriedAt { get; init; }
    /// <summary>When GitHub last answered.</summary>
    public DateTimeOffset? CheckedAt { get; init; }
    public OfferedRelease? Latest { get; init; }
    /// <summary>The highest version ever verified here: a lower one is never offered again.</summary>
    public Version? Highest { get; init; }
    /// <summary>The version the user was last told of.</summary>
    public Version? Told { get; init; }
    public UpdateAttempt? Attempt { get; init; }
    public UpdateFailure? Failed { get; init; }
    /// <summary>The last version that was installed, or whose installer was started without a press, whatever came of it: it never starts unasked again, a way back by hand included.</summary>
    public Version? AutoRun { get; init; }
}
