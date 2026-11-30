namespace BluettiWatcher.Runtime;

/// <summary>Where a forecast stands in its cut: the time of the cut's first reading, and whether eco has come on in it.</summary>
internal readonly record struct CutState(long StartAt, bool EcoSeen);
