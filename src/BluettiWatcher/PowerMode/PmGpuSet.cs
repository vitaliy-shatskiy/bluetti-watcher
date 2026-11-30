namespace BluettiWatcher.PowerMode;

internal sealed record PmGpuSet(bool Reached, double? Applied, bool TimedOut, string Why);
