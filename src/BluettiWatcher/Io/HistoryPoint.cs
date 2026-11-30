namespace BluettiWatcher.Io;

/// <summary>One 5-minute point of the cloud's power curve: SOC %, powers in W (design.md §4a).</summary>
internal sealed record HistoryPoint(DateTimeOffset At, double Soc, double? InAc, double? InDc, double? OutAc, double? OutDc);
