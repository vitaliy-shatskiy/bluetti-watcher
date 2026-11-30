namespace BluettiWatcher.Modes;

/// <summary>
/// The status of one action of the active mode (<paramref name="Index"/> into its actions); <paramref name="Code"/> is the
/// module's reason code when it cannot run (<see cref="ModuleAvailability.Code"/>), null otherwise.
/// </summary>
internal sealed record ActionReport(int Index, string TypeId, ActionStatus Status, string Detail, string? Code = null);
