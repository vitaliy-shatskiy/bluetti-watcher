using BluettiWatcher.Decision;

namespace BluettiWatcher.Io;

/// <summary>The power-mode flag as power-mode-flag.ps1's Read-PowerModeFlag sees it (the fields the service uses).</summary>
internal sealed record PowerModeFlag(string Mode, string Source, string By, DateTimeOffset? At, DateTimeOffset? UntilAt,
    bool Expired, DateTimeOffset? ReplacedUntilAt)
{
    public static PowerModeFlag Normal { get; } = new("normal", "manual", "", null, null, false, null);
    public FlagView View => new(Mode, Source, By, At);
}
