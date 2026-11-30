namespace BluettiWatcher.Runtime;

/// <summary>The measured discharge over a window: SOC points per hour, the mean output, and whether it is clean enough to learn from.</summary>
internal readonly record struct MeasuredRate(double Rate, double MeanLoad, bool Clean);
