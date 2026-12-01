using System.Text.Json.Serialization;

namespace BluettiWatcher.Modes;

/// <summary>
/// The selector's saved state: Auto or a held manual mode, and Auto's last pick (kept while no rule matches, and the rule
/// in force for its hysteresis).
/// </summary>
internal sealed record Selection
{
    public SelectionKind Kind { get; init; }
    /// <summary>The held mode when <see cref="Kind"/> is <see cref="SelectionKind.Manual"/>.</summary>
    public string? ManualModeId { get; init; }
    /// <summary>When the held mode ends and Auto chooses again (a manual eco); null = held until Auto is pressed (a pick on the page or in the tray).</summary>
    public DateTimeOffset? Until { get; init; }
    /// <summary>The <c>since</c> of the <c>off</c> the flag held when a mode with an <see cref="Until"/> was chosen: any other one ends it.</summary>
    public string? OffBefore { get; init; }
    /// <summary>The mode Auto chose last; null before any rule matched.</summary>
    public string? AutoModeId { get; init; }
    /// <summary>The index of the rule in force (its hysteresis applies); null when none.</summary>
    public int? AutoRule { get; init; }

    /// <summary>The longest manual eco: the 25 hours to a wall-clock time across the autumn clock change, and the command's own way here.</summary>
    public static readonly TimeSpan MaxEco = TimeSpan.FromHours(25) + TimeSpan.FromMinutes(1);

    public static readonly Selection Auto = new();

    /// <summary>Back to the rules, Auto's last pick kept.</summary>
    public Selection Released() => this with { Kind = SelectionKind.Auto, ManualModeId = null, Until = null, OffBefore = null };

    /// <summary><paramref name="modeId"/> held: until Auto is pressed, or to <paramref name="until"/> when it has an end.</summary>
    public Selection Held(string modeId, DateTimeOffset? until = null, string? offBefore = null) =>
        this with { Kind = SelectionKind.Manual, ManualModeId = modeId, Until = until, OffBefore = offBefore };

    /// <summary>A manual eco with an end (the power-mode command's).</summary>
    [JsonIgnore]
    public bool TimedEco => Kind == SelectionKind.Manual && Until is not null;
}
