namespace BluettiWatcher.Modes;

/// <summary>One flag write of the modes engine.</summary>
/// <param name="Word">The active mode's word.</param>
/// <param name="EcoUntil">The end of a manual eco; null = none.</param>
/// <param name="KeepEmergency">The end of a manual eco caused it: an emergency switched on by hand stays.</param>
internal sealed record FlagWordWrite(FlagWord Word, DateTimeOffset? EcoUntil = null, bool KeepEmergency = false);
