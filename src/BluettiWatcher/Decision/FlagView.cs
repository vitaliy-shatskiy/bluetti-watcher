namespace BluettiWatcher.Decision;

/// <summary>The power-mode flag as the decision sees it; mode <c>unreadable</c> when it cannot be trusted.</summary>
internal sealed record FlagView(string Mode, string Source, string By, DateTimeOffset? SinceAt)
{
    public static FlagView Normal { get; } = new("normal", "manual", "", null);
    public static FlagView Unreadable { get; } = new("unreadable", "", "", null);
}
