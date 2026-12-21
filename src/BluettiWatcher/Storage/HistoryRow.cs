namespace BluettiWatcher.Storage;

/// <summary>A history row as the page reads it (raw, or an average over a bucket). Mains null = the readings cannot tell.</summary>
internal sealed record HistoryRow(long At, double? Soc, double? InAc, double? InDc, double? OutAc, double? OutDc, double? Volt, double? Hz, double? Mains, string? Mode);
