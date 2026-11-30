using System.Globalization;

namespace BluettiWatcher.Runtime;

/// <summary>
/// The battery model as fitted from the station's history: the loss model, the eco profile, and the P10-P90 of the
/// drain error (SOC points an hour, real minus forecast) over held-out cuts at the longest horizon with enough of them;
/// null bounds = too few. Kept in the meta table as "idle;perWh;cleanHours;errLo;errHi;fittedAt", then with an eco
/// profile ";ratio;share;delaySec;maxDelaySec" (invariant culture, empty = none).
/// </summary>
internal sealed record FittedRuntime(LossFit Fit, double? ErrLo, double? ErrHi, long FittedAt, EcoProfile? Eco = null)
{
    public string Format()
    {
        static string N(double? v) => v is { } x ? x.ToString("R", CultureInfo.InvariantCulture) : "";
        string s = string.Join(';', N(Fit.Idle), N(Fit.PerWh), N(Fit.CleanHours), N(ErrLo), N(ErrHi), FittedAt.ToString(CultureInfo.InvariantCulture));
        return Eco is { } e
            ? string.Join(';', s, N(e.Ratio), N(e.Share), e.DelaySec.ToString(CultureInfo.InvariantCulture), e.MaxDelaySec.ToString(CultureInfo.InvariantCulture))
            : s;
    }

    /// <summary>
    /// A stored model, or null when it is missing, damaged (no fit time included), or outside the physical bounds for this
    /// config. The first six fields are the model; anything after them that is not a sound eco profile of four fields is
    /// dropped alone and the model stands without it.
    /// </summary>
    public static FittedRuntime? Parse(string? raw, StationConfig c)
    {
        var p = (raw ?? "").Split(';');
        if (p.Length < 6) return null;
        static double? D(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v : null;
        if (D(p[0]) is not { } idle || D(p[1]) is not { } perWh || D(p[2]) is not { } hours
            || !long.TryParse(p[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out long at) || at <= 0) return null;
        var fit = new LossFit(idle, perWh, hours);
        double? lo = D(p[3]), hi = D(p[4]);
        if (lo is null != hi is null || lo > hi) (lo, hi) = (null, null);
        EcoProfile? eco = null;
        if (p.Length == 10 && D(p[6]) is { } ratio && D(p[7]) is { } share
            && long.TryParse(p[8], NumberStyles.Integer, CultureInfo.InvariantCulture, out long delay)
            && long.TryParse(p[9], NumberStyles.Integer, CultureInfo.InvariantCulture, out long maxDelay)
            && new EcoProfile(ratio, share, delay, maxDelay) is { Sound: true } e) eco = e;
        return DischargeModel.Physical(fit, c) && hours >= 0 ? new(fit, lo, hi, at, eco) : null;
    }
}
