using System.Runtime.InteropServices;

namespace BluettiWatcher.Runtime;

/// <summary>
/// The station's loss model in SOC points: drain(P) = <see cref="Idle"/> + <see cref="PerWh"/> x P points an hour, P the
/// output in W. In watts: battery power = P0 + (1 + k) x P, P0 = Idle x capacity / 100, 1 + k = PerWh x capacity / 100.
/// Capacity and k are not told apart by SOC drops (only their ratio is), so the model keeps the ratio and reads P0 and k
/// at the configured capacity. <see cref="CleanHours"/>: the clean discharge it was fitted on, 0 = the prior alone.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct LossFit(double Idle, double PerWh, double CleanHours)
{
    /// <summary>SOC points an hour at <paramref name="load"/> W.</summary>
    public double Drain(double load) => Idle + PerWh * Math.Max(0, load);

    /// <summary>P0, the idle draw in W at the configured capacity.</summary>
    public double IdleW(StationConfig c) => Idle * c.CapacityWh / 100;

    /// <summary>k, the proportional loss at the configured capacity.</summary>
    public double K(StationConfig c) => PerWh * c.CapacityWh / 100 - 1;
}
