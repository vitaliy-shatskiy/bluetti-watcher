namespace BluettiWatcher.Io;

/// <summary>One day's answer. Hourly = the cloud keeps only hourly points for the day: none are given back.</summary>
internal sealed record HistoryDay(int? MsgCode, List<HistoryPoint> Points, bool Hourly, string Why);
