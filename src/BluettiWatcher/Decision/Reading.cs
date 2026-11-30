namespace BluettiWatcher.Decision;

/// <summary>One answer of the station. A missing or unparseable field is null. Grid* = the grid input (AC200PL over Bluetooth only).</summary>
internal sealed record Reading(double? Soc, double? InAc, double? OutAc, string? Mode,
    double? InDc = null, double? OutDc = null, double? Volt = null, double? Hz = null, string? Source = null,
    double? GridVolt = null, double? GridHz = null, StationExtras? Extras = null);
