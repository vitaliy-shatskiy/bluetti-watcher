using BluettiWatcher.Decision;

namespace BluettiWatcher;

/// <summary>Power modes v2 (modes.engine = v2): the engine, the hibernation setting and the Auto rules' poll.</summary>
internal sealed partial class StationService
{
    /// <summary>The modes engine; null = the legacy switch path (eco / off commands, the page's Auto / Eco / Max).</summary>
    public BluettiWatcher.Modes.ModesEngine? Modes { get; init; }

    /// <summary>
    /// Hibernation is off: the modes' autoHibernate setting, or the <c>no-hibernate</c> file on the legacy switch path (the
    /// modes carry that file into the setting at start and rename it).
    /// </summary>
    private bool HibernateOff => Modes is null ? File.Exists(KillSwitch) : !Modes.AutoHibernate;

    /// <summary>
    /// Under v2 the station's eco and mains-back run no switch command (the modes own the plan and the flag word) and no
    /// <c>actions.eco</c> / <c>actions.normal</c> line: those are the built-in Eco's command pair, run on entering and leaving it.
    /// </summary>
    private void ModesTransition(StationAction a, DateTimeOffset now)
    {
        bool eco = a == StationAction.EcoOn;
        AddEvent(now, eco ? "eco-on" : "mains-back", ModesV2Detail);
        if (!eco) Complete(a, now);
    }

    /// <summary>The detail of a station eco-on / mains-back under v2: the tray stays silent on it, the mode change notifies.</summary>
    public const string ModesV2Detail = "modes v2: the Auto rules choose the mode";

    /// <summary>The start of the next planned outage (the DTEK module's schedule); null or unset = unknown, so cutWithin rules match nothing.</summary>
    public Func<DateTimeOffset?>? NextCut { get; set; }

    private DateTimeOffset? ReadNextCut()
    {
        try { return NextCut?.Invoke(); }
        catch (Exception e) when (e is not OperationCanceledException) { log($"modes: next cut unknown: {e.GetType().Name}: {e.Message}"); return null; }
    }

    /// <summary>
    /// The planned outage the cutWithin rules wait for. Inside a running window with mains on, a cut that has not come yet is
    /// still due (it is late): the window's own start, 0 minutes. Mains back after the window began means the cut is over
    /// early: the next window that starts after now.
    /// </summary>
    internal static DateTimeOffset? CutAhead(DateTimeOffset? running, DateTimeOffset? upcoming, DateTimeOffset? mainsBackAt, DateTimeOffset now) =>
        running is { } start && start <= now && mainsBackAt is { } back && back > start ? upcoming : running;

    /// <summary>Minutes until the next planned outage: 0 while a cut is on, null when no outage is known.</summary>
    internal static double? MinutesToCut(bool cutOn, DateTimeOffset? nextStart, DateTimeOffset now)
    {
        if (cutOn) return 0;
        return nextStart is { } at ? Math.Max(0, (at - now).TotalMinutes) : null;
    }

    /// <summary>The modes' poll: the Auto rules see mains, battery and the outage schedule as this poll left them. A failure never stops the poll.</summary>
    private async Task StepModesAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (Modes is null) return;
        (bool? on, TimeSpan? since) = _state switch
        {
            { Grid: Grid.Off, OffSince: { } off } => (false, now - off),
            { Grid: Grid.On, OnSince: { } back } => (true, now - back),
            _ => ((bool?)null, (TimeSpan?)null),
        };
        var input = new BluettiWatcher.Modes.SelectorInput(on, since, _state.LastSoc, MinutesToCut(_state.Cut, ReadNextCut(), now), now);
        // The station's own emergency, from the decision state: a flag word left by an emergency that is over is the modes' to replace.
        try { await Modes.StepAsync(input, StationEmergency, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { log($"modes: step failed: {e.GetType().Name}: {e.Message}"); }
    }
}
