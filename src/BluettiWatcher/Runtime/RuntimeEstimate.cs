namespace BluettiWatcher.Runtime;

/// <summary>
/// A battery-time estimate. <see cref="Source"/>: <c>model</c> (the loss model fitted from the station's history),
/// <c>rate</c> (the measured drop), <c>learned</c> (capacity x the learned efficiency), <c>config</c> (capacity x the
/// configured efficiency); null with no estimate (on mains, no load). <see cref="MeasuredEfficiency"/>: this window's
/// efficiency, set only when the window is clean enough to learn from. <see cref="HoursLeftLow"/> and
/// <see cref="HoursLeftHigh"/>: the model's P10-P90 range, set only with <c>model</c> and an interval; high null = unbounded.
/// </summary>
internal sealed record RuntimeEstimate(double? HoursLeft, double? HoursToHibernate, string? Source, double? RatePerHour, double? MeasuredEfficiency,
    double? HoursLeftLow = null, double? HoursLeftHigh = null)
{
    public static readonly RuntimeEstimate None = new(null, null, null, null, null);
}
