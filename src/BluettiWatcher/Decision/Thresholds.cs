namespace BluettiWatcher.Decision;

/// <summary>
/// The battery levels one poll applies: each at least the configured one, raised by the measured drain
/// (<see cref="StationDecision.Effective"/>). <see cref="DrainPerHour"/>: the drain they follow, capped; null = the configured levels.
/// </summary>
internal sealed record Thresholds(double EmergencyAt, double StopAt, double WarnAt, double HibernateAt, double? DrainPerHour)
{
    public double At(LevelStep step) => step switch
    {
        LevelStep.Emergency => EmergencyAt,
        LevelStep.Stop => StopAt,
        LevelStep.Warn => WarnAt,
        _ => HibernateAt,
    };
}
