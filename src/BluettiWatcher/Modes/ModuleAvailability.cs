namespace BluettiWatcher.Modes;

/// <summary>
/// Whether a module can run here; <paramref name="Reason"/> says why not (shown as "unavailable", never a silent fallback),
/// <paramref name="Code"/> names that reason for the page when it is one the user can fix (null = no such code).
/// </summary>
internal sealed record ModuleAvailability(bool Available, string Reason = "", string? Code = null)
{
    public static readonly ModuleAvailability Yes = new(true);

    public static ModuleAvailability No(string reason, string? code = null) => new(false, reason, code);
}
