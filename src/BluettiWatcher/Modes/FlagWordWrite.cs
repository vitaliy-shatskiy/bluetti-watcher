namespace BluettiWatcher.Modes;

/// <summary>One flag write of the modes engine.</summary>
/// <param name="Word">The active mode's word.</param>
/// <param name="EcoUntil">The end of a manual eco; null = none.</param>
/// <param name="Guard">What in the flag the write leaves as it is.</param>
/// <param name="EmergencySeen">The <c>since</c> of the emergency the write was decided over; "" = none.</param>
internal sealed record FlagWordWrite(FlagWord Word, DateTimeOffset? EcoUntil = null, FlagGuard Guard = FlagGuard.None, string EmergencySeen = "");
