using System.Runtime.InteropServices;

namespace BluettiWatcher.Runtime;

/// <summary>
/// What eco mode does to the load, learned from the cuts that saw it come on: <see cref="Ratio"/> = the load after eco
/// over the load before it (shrunk toward 1), <see cref="Share"/> = the share of cuts that got eco (shrunk toward 0),
/// <see cref="DelaySec"/> = the median time from a cut's first reading to eco on, <see cref="MaxDelaySec"/> = the latest
/// seen (eco not on by then is not coming). <see cref="None"/>, no eco history, changes nothing.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct EcoProfile(double Ratio, double Share, long DelaySec, long MaxDelaySec)
{
    public static readonly EcoProfile None = new(1, 0, 0, 0);

    /// <summary>The ratio's bounds as eco's: a mode that more than doubles the load, or cuts it by over 90 %, is not eco.</summary>
    public const double MinRatio = 0.1, MaxRatio = 2;

    /// <summary>The expected load factor once eco is due: the ratio, weighed by the chance that eco comes.</summary>
    public double Factor => 1 + Share * (Ratio - 1);

    /// <summary>
    /// Within the bounds <see cref="DischargeModel.Learn"/> can produce: a ratio within <see cref="MinRatio"/>-<see cref="MaxRatio"/>,
    /// a share from 0 to under 1 (the prior's cuts keep it under), delays in order. The factor then stays above 0.
    /// </summary>
    public bool Sound => double.IsFinite(Ratio) && Ratio >= MinRatio && Ratio <= MaxRatio && double.IsFinite(Share) && Share >= 0 && Share < 1
        && DelaySec >= 0 && MaxDelaySec >= DelaySec;
}
