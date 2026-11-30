namespace BluettiWatcher.Runtime;

/// <summary>A forecast error: predicted minus real SOC <see cref="Horizon"/> minutes ahead, made <see cref="Early"/> = in a cut's first 30 minutes.</summary>
internal readonly record struct Residual(int CutIndex, int Horizon, bool Early, double Error);
