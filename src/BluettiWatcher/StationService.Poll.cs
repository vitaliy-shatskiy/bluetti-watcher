using BluettiWatcher.Decision;
using BluettiWatcher.Io;
using BluettiWatcher.Storage;

namespace BluettiWatcher;

/// <summary>The phases of <see cref="PollAsync"/> that run under the gate: each called from inside its try, in this order.</summary>
internal sealed partial class StationService
{
    /// <summary>The poll's decision on its reading: the row, the last accepted reading, the state saved, and what they say.</summary>
    private (StationDecisionResult D, ReadingStatus Status) DecideAndRecord(Reading? reading, DateTimeOffset now)
    {
        double? drain = Drain(reading, now);
        var d = StationDecision.Decide(reading, _state, _flag?.View ?? FlagView.Unreadable, now, config, drain);
        var status = StatusOf(reading, d.Rejected);
        store.AddReading(now, reading, status, d.Rejected);
        string? sourceBefore = _last?.Source;
        if (status == ReadingStatus.Accepted) { _last = reading; _lastAt = now; _drain = drain; }
        bool cutBefore = _state.Cut || _state.CutBeforeGap;
        bool silentBefore = _state.Silent;
        // Taken from the state before the decision: a gap that resets the decision's state does not re-fire the alert.
        // An accepted reading only, as for everything else the decision trusts (accepted = not null, a null one is missed).
        var (gridHigh, gridAlert) = GridVoltageAlarm.Step(_state.GridVoltHigh, status == ReadingStatus.Accepted ? reading!.GridVolt : null);
        bool gridRearmed = _state.GridVoltHigh && !gridHigh;
        _state = d.State;
        _state.GridVoltHigh = gridHigh;
        store.SaveState(_state);
        // Mains back confirmed: the cut is over, so the next cut's entries start their commands again.
        if (cutBefore && !_state.Cut && !_state.CutBeforeGap) onState?.CutEnded();

        LogReading(reading, status, d, sourceBefore, silentBefore);

        GridEvents(reading, gridAlert, gridRearmed, now);
        if (status == ReadingStatus.Accepted) StationAlarmEvents(reading!.Extras, now);
        return (d, status);
    }

    /// <summary>Missed when no reading came, rejected when the check found a reason, else accepted.</summary>
    private static ReadingStatus StatusOf(Reading? reading, string rejected)
    {
        if (reading is null) return ReadingStatus.Missed;
        return rejected.Length > 0 ? ReadingStatus.Rejected : ReadingStatus.Accepted;
    }

    private void LogReading(Reading? reading, ReadingStatus status, StationDecisionResult d, string? sourceBefore, bool silentBefore)
    {
        // Spec 3.1 AC6: every cloud reading is logged with its source, and the first Bluetooth one after it.
        if (status == ReadingStatus.Rejected) log($"reading rejected{From(reading)}: {d.Rejected} (miss {_state.Misses})");
        else if (status == ReadingStatus.Accepted && (FromCloud(reading!.Source) || FromCloud(sourceBefore)))
            log($"reading accepted{From(reading)}: battery {Fmt(reading.Soc!.Value)} %");
        // A miss is logged at the first, at the turn to silent and every 15th after; each one is a row (an event) all the same.
        else if (status == ReadingStatus.Missed && (_state.Misses <= 1 || _state.Silent != silentBefore || _state.Misses % MissLogEvery == 0)) log($"no answer from the station (miss {_state.Misses}){(_state.Silent ? " - station silent" : "")}");
    }

    private void GridEvents(Reading? reading, bool gridAlert, bool gridRearmed, DateTimeOffset now)
    {
        if (gridAlert)
        {
            string high = $"grid input {Fmt(reading!.GridVolt!.Value)} V, above {Fmt(GridVoltageAlarm.HighAt)} V";
            store.AddEvent(now, StateActions.GridHigh, high);
            log(high);
            onState?.Fire(StateActions.GridHigh);
        }
        else if (gridRearmed) log($"grid input {Fmt(reading!.GridVolt!.Value)} V, under {Fmt(GridVoltageAlarm.RearmBelow)} V: the high-voltage alert re-armed");
    }

    /// <summary>The decision's actions in order; the hibernation is not among them (<see cref="HibernateOrWakeAsync"/>).</summary>
    private async Task RunActionsAsync(StationDecisionResult d, Reading? reading, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var a in d.Actions)
        {
            switch (a)
            {
                case StationAction.EcoOn or StationAction.MainsBack when Modes is not null:
                    ModesTransition(a, now);
                    break;
                case StationAction.EcoOn:
                    var eco = await GatedAsync("eco-on", now, () => actions.StationEcoAsync(ct));
                    if (eco is { Ok: true })
                    {
                        store.AddEvent(now, "eco-on", eco.CommandLine);
                        onState?.Enter(StateActions.Eco);
                    }
                    break;
                case StationAction.EmergencyOn:
                    var em = await GatedAsync("emergency-on", now, () => actions.StationEmergencyAsync(ct));
                    if (em is { Ok: true }) { store.AddEvent(now, "emergency-on", em.CommandLine); Complete(a, now); onState?.Enter(StateActions.Emergency); }
                    break;
                case StationAction.MainsBack:
                    var off = await GatedAsync("mains-back", now, () => actions.LiftAsync(ct));
                    if (off is { Ok: true }) { store.AddEvent(now, "mains-back", off.CommandLine); Complete(a, now); onState?.Enter(StateActions.Normal); }
                    break;
                case StationAction.Stop:
                    store.AddEvent(now, "stop", $"battery {Fmt(reading!.Soc!.Value)} % - the flag says critical");
                    onState?.Enter(StateActions.Stop);
                    break;
                case StationAction.HibernateWarning:
                    onState?.Enter(StateActions.HibernateWarn);
                    store.AddEvent(now, "hibernate-warning", HibernateWarningText(reading!));
                    break;
                case StationAction.HibernateDelayed:
                    string text = $"battery {Fmt(reading!.Soc!.Value)} % - hibernate held back: the baseline moved at {Clock(_state.RebasedAt!.Value)}; "
                        + $"allowed from {Clock(_state.HibernateDelayedUntil!.Value)} if the battery stays at or under {Fmt(config.HibernateAt)} %";
                    store.AddEvent(now, "hibernate-delayed", text);
                    log(text);
                    break;
                case StationAction.ModeDropped:
                    // The decision dropped the page choice and left the reason in the state, saved above.
                    store.AddEvent(now, "mode-dropped", _state.ModeError);
                    log($"mode: {_state.ModeError}");
                    break;
                default:
                    break;   // Hibernate: below, after the battery write, behind its guard
            }
        }
    }

    private string HibernateWarningText(Reading reading) =>
        $"battery {Fmt(reading.Soc!.Value)} % - " + (RebaseMayDelay(_state)
            ? $"the baseline moved at {Clock(_state.RebasedAt!.Value)}: the PC hibernates only after {Minutes(config.RebaseHibernateConfirmSec)} at or under {Fmt(config.HibernateAt)} %"
            : $"the PC hibernates at {Fmt(config.HibernateAt)} %");

    /// <summary>
    /// The reading goes into the flag after the mode and before a hibernation: the level is what sessions hear. Best effort:
    /// a failure is an event and backs off; no level waits for it.
    /// </summary>
    private async Task WriteBatteryAsync(StationDecisionResult d, DateTimeOffset now, CancellationToken ct)
    {
        if (d.Battery is { } b && BatteryWritePolicy.ShouldWrite(_battery, b, now, config))
        {
            var r = await GatedAsync("battery", now, () => actions.BatteryAsync(b, config.HibernateAt, ct));
            if (r is { Ok: true }) _battery = new BatteryWritten(b.Soc, b.Level, b.Mains, now);
        }
    }

    /// <summary>The hibernation the decision asked for, then the wake's step on what this poll heard.</summary>
    private async Task HibernateOrWakeAsync(StationDecisionResult d, Reading? reading, ReadingStatus status, DateTimeOffset now, CancellationToken ct)
    {
        (Reading Reading, bool Accepted)? fresh = null;
        if (d.Actions.Contains(StationAction.Hibernate) && _backoff.Open(HibernateKey, now)) fresh = await HibernateAsync(d, ct);
        // The wake: off on mains; after the timer woke the PC, the hibernation again on battery at or under the level or
        // with no reading (spec 4.1e). A fresh reading the hibernation above took supersedes the poll's: one on mains
        // that refused it is never followed by a hibernation on the older reading.
        // A fresh reading that was rejected says nothing: the poll's own (accepted) reading stands.
        var (heard, accepted) = fresh is { Accepted: true } f ? (f.Reading, true) : (reading, status == ReadingStatus.Accepted);
        if (wake is not null && await wake.AfterPollAsync(now, heard, accepted, ct) is var step and not WakeStep.None
            && _backoff.Open(HibernateKey, now)) await RehibernateAsync(step, ct);
    }
}
