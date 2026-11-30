using BluettiWatcher.Decision;

namespace BluettiWatcher.Io;

/// <summary>Every change on this PC goes through the power-mode switch (<c>BluettiWatcher.exe power-mode</c>); nothing else writes the flag.</summary>
internal interface IPowerModeActions
{
    Task<ActionResult> StationEcoAsync(CancellationToken ct);
    Task<ActionResult> StationEmergencyAsync(CancellationToken ct);
    Task<ActionResult> LiftAsync(CancellationToken ct);
    Task<ActionResult> BatteryAsync(BatteryReport battery, double hibernateAt, CancellationToken ct);
}
