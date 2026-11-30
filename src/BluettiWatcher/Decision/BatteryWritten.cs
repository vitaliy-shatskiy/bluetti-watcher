namespace BluettiWatcher.Decision;

/// <summary>The battery reading the flag last received.</summary>
internal sealed record BatteryWritten(double Soc, Level Level, bool Mains, DateTimeOffset At);
