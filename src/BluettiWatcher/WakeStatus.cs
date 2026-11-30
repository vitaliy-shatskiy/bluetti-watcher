namespace BluettiWatcher;

/// <summary>The wake as /api/now gives it.</summary>
internal sealed record WakeStatus(int EveryMinutes, double FloorPercent, bool Armed, DateTimeOffset? WakeAt, bool Owed, string Error);
