using System.Globalization;
using BluettiWatcher.Decision;
using BluettiWatcher.Io;
using BluettiWatcher.Runtime;
using BluettiWatcher.Storage;

namespace BluettiWatcher;

/// <summary>
/// One poll: a reading, a stored row, the decision, its actions. The state is saved before anything is switched; an
/// action's success is added to it afterwards. Every failing command backs off (<see cref="Backoff"/>) and each failure is
/// an event the page shows. The config's <c>actions</c> run on entering a state (<see cref="StateActions"/>), never awaited.
/// </summary>
internal sealed partial class StationService(StationConfig config, IStationReader reader, IPowerModeActions actions, IHibernator hibernator,
    IFlagReader flagReader, StationStore store, TimeProvider time, Action<string> log, WakeKeeper? wake = null, StateActions? onState = null) : IDisposable
{
    /// <summary>A time people read, in the PC's local zone (the time provider's).</summary>
    private string Clock(DateTimeOffset at) => FlagFileReader.Clock(at, time.LocalTimeZone);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Backoff _backoff = new();
    private readonly SemaphoreSlim _wake = new(0, int.MaxValue);
    /// <summary>A page choice saved: wakes <see cref="RunPressesAsync"/>, which never waits for a station read.</summary>
    private readonly SemaphoreSlim _press = new(0, int.MaxValue);
    private StationState _state = store.LoadState();
    private BatteryWritten? _battery;
    private Reading? _last;
    private DateTimeOffset? _lastAt;
    private double? _drain;
    private DateTimeOffset? _lastPollAt;
    private PowerModeFlag? _flag;
    private readonly Lock _settledGate = new();
    /// <summary>Completed while no page choice waits; a new one while a choice is saved and not yet applied, refused or failed.</summary>
    private TaskCompletionSource _settled = Settled();

    private static TaskCompletionSource Settled()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        done.SetResult();
        return done;
    }

    /// <summary>
    /// Returns when the saved page choice is applied, refused or has failed (at once when none waits), or after
    /// <paramref name="wait"/>: the page's "applying" ends on this event, not on a timer.
    /// </summary>
    public async Task WaitModeSettledAsync(TimeSpan wait, CancellationToken ct)
    {
        long start = time.GetTimestamp();
        // A choice saved before a restart waits too: the signal is brought up to date under the gate (a poll's commands may
        // hold it, so the wait for it counts against the same bound).
        if (await _gate.WaitAsync(wait, ct))
        {
            try { Signal(); }
            finally { _gate.Release(); }
        }
        var left = wait - time.GetElapsedTime(start);
        if (left <= TimeSpan.Zero) return;
        Task settled;
        lock (_settledGate) settled = _settled.Task;
        try { await settled.WaitAsync(left, ct); }
        catch (TimeoutException) { /* still applying: the caller answers with the state as it is */ }
    }

    /// <summary>The settle signal after a change of the page choice. Always called under the gate: it reads the state.</summary>
    private void Signal()
    {
        bool waiting = (_state.ModePending is not null && _state.ModeError.Length == 0) || Volatile.Read(ref _autoAwaitsReading);
        lock (_settledGate)
        {
            if (!waiting) _settled.TrySetResult();
            else if (_settled.Task.IsCompleted) _settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public void Dispose()
    {
        _gate.Dispose();
        _wake.Dispose();
        _press.Dispose();
    }

    public StationState State => _state.Clone();
    public Reading? LastAccepted => _last;
    public DateTimeOffset? LastAcceptedAt => _lastAt;
    public DateTimeOffset? LastPollAt => _lastPollAt;
    public PowerModeFlag? LastFlag => _flag;
    /// <summary>The wake of a hibernated PC (spec 4.1); null when the service runs without one.</summary>
    public WakeStatus? Wake => wake?.Status;

    private string KillSwitch => Path.Combine(config.DataDir, "no-hibernate");

    private static string Fmt(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Minutes(int sec) => $"{Fmt(sec / 60.0)} minutes";

    private static string From(Reading? r) => r?.Source switch { null => "", "cloud" => " from the cloud", "cloud-history" => " from the cloud history", var s => $" from {s}" };

    private static bool FromCloud(string? source) => source is "cloud" or "cloud-history";

    /// <summary>A rebase is remembered in this cut and its confirmation is not over: hibernate waits for it.</summary>
    private bool RebaseMayDelay(StationState s) =>
        s.RebasedAt is not null && s.RebaseConfirmedSec < config.RebaseHibernateConfirmSec;

    /// <summary>Runs <paramref name="run"/> unless its backoff is closed; null = not run (backing off).</summary>
    private async Task<ActionResult?> GatedAsync(string key, DateTimeOffset now, Func<Task<ActionResult>> run)
    {
        if (!_backoff.Open(key, now)) return null;
        var r = await run();
        if (r.Ok) _backoff.Succeeded(key);
        else if (!r.DryRun) Failed(key, now, $"{r.CommandLine} -> exit {r.ExitCode}: {r.LastLine}");
        return r;
    }

    private void Failed(string key, DateTimeOffset now, string detail)
    {
        var next = _backoff.Failed(key, now);
        string text = $"{key} failed: {detail} - next try {Clock(next)}";
        AddEvent(now, "action-failed", text);
        log(text);
    }

    private bool _storeFailing;

    /// <summary>
    /// A write to station.db, best effort (design.md §6): a full disk or an I/O error leaves the state in memory, the
    /// actions and the hibernation running. Said once per streak of failures and once when writes work again.
    /// </summary>
    private void Persist(Action write)
    {
        try { write(); }
        catch (System.Data.Common.DbException e)
        {
            if (!_storeFailing) log($"storage: write failed - {e.GetType().Name}: {e.Message}; the decision, actions and hibernate go on unsaved");
            _storeFailing = true;
            return;
        }
        if (_storeFailing) log("storage: writes work again");
        _storeFailing = false;
    }

    private void AddEvent(DateTimeOffset at, string kind, string detail) => Persist(() => store.AddEvent(at, kind, detail));

    private void AddReading(DateTimeOffset at, Reading? r, ReadingStatus status, string reason) => Persist(() => store.AddReading(at, r, status, reason));

    private void SaveState() => Persist(() => store.SaveState(_state));

    private void Complete(StationAction a, DateTimeOffset now)
    {
        _state = StationDecision.Complete(_state, a, now);
        SaveState();
    }

    /// <summary>
    /// The measured drain at this reading (battery points per hour) the levels follow; null on mains, with too little or
    /// stale data, or when the history cannot be read (the configured levels apply).
    /// </summary>
    private double? Drain(Reading? reading, DateTimeOffset now)
    {
        if (reading is null || config.RateWindowMin <= 0) return null;
        long nowSec = now.ToUnixTimeSeconds();
        try { return RuntimeEstimator.DrainPerHour(reading, store.History(DrainFrom(nowSec), nowSec + 1, 1), nowSec, config); }
        catch (Exception e) when (e is System.Data.Common.DbException or InvalidOperationException)
        {
            log($"drain: history read failed - {e.GetType().Name}: {e.Message}; the configured levels apply");
            return null;
        }
    }

    /// <summary>station.db meta: the Unix second of the last station change (design.md §4 Station identity).</summary>
    public const string StationChangedKey = "stationChangedAt";

    private long _stationChangedAt = long.TryParse(store.GetMeta(StationChangedKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out long at) ? at : 0;

    /// <summary>The station changed: from now on the measured drain reads no history of the old one, after a restart too.</summary>
    public void StationChanged()
    {
        long at = time.GetUtcNow().ToUnixTimeSeconds();
        store.SetMeta(StationChangedKey, at.ToString(CultureInfo.InvariantCulture));
        Interlocked.Exchange(ref _stationChangedAt, at);
    }

    /// <summary>Where the drain's history window starts: <see cref="StationConfig.RateWindowMin"/> back, never before the last station change.</summary>
    internal long DrainFrom(long nowSec) => Math.Max(nowSec - config.RateWindowMin * 60L, Interlocked.Read(ref _stationChangedAt));

    /// <summary>The levels of the last accepted reading: the configured ones raised by its measured drain.</summary>
    public Thresholds Thresholds => StationDecision.Effective(config, _drain);

    /// <summary>The station's codes active and its over-temperature state; in memory, so a code still set after a restart is said once more.</summary>
    private IReadOnlySet<string> _stationCodes = new HashSet<string>(StringComparer.Ordinal);
    private bool _stationHot;
    private string[] _stationWarnings = [];
    private string[] _stationFaults = [];
    private double? _stationTempMax;

    /// <summary>The station's active warnings, faults and over-temperature as the last reading that carried them said (the tray's alarm list).</summary>
    public StationAlarmState StationAlarmsNow => new(_stationWarnings, _stationFaults, _stationHot, _stationTempMax);

    /// <summary>The station's own warnings, faults and temperature (V2 stations): an event row and the config's action per change.</summary>
    private void StationAlarmEvents(StationExtras? extras, DateTimeOffset now)
    {
        var (codes, hot, events) = StationAlarms.Step(_stationCodes, _stationHot, extras, config.StationTempHighC);
        _stationCodes = codes;
        _stationHot = hot;
        if (extras is { Warnings: { } warnings, Faults: { } faults })
        {
            _stationWarnings = [.. warnings.Distinct(StringComparer.Ordinal)];
            _stationFaults = [.. faults.Distinct(StringComparer.Ordinal)];
        }
        if (extras?.TempMax is { } t) _stationTempMax = t;
        foreach (var e in events)
        {
            AddEvent(now, e.Kind, e.Detail);
            log(e.Detail);
            onState?.Fire(e.Kind);
        }
    }

    /// <summary>True while the first run waits for the setup card (<see cref="SourceModule.NeedsSetup"/>): no poll reads; null = never.</summary>
    public Func<bool>? NeedsSetup { get; set; }

    private int Dropped()
    {
        log("reading dropped: the reading sources or the station changed while it was read");
        Volatile.Write(ref _pollWanted, true);
        return config.PollSec;
    }

    /// <summary>One poll. Returns the delay in seconds before the next one.</summary>
    public async Task<int> PollAsync(CancellationToken ct)
    {
        // Every source switched off: no read, no decision, no row (design.md §4 No station).
        if (config.SourcesOff)
        {
            await SourcesOffAsync(ct);
            return config.PollSec;
        }
        // A first run whose cloud account holds no device of the model looked for: nothing to read until the setup card names one.
        if (NeedsSetup?.Invoke() == true) return config.PollSec;
        long generation = config.ChoiceGeneration;
        var reading = await reader.ReadAsync(ct);
        var now = time.GetLocalNow();   // the reading's time: when it arrived, before any lock
        // A switch or the station changed while it was read: the answer belongs to the old choice, never stored nor a miss.
        if (config.ChoiceGeneration != generation) return Dropped();
        // This read found that the account holds no such device: no miss, no silence (design.md §4 First-run setup).
        if (reading is null && NeedsSetup?.Invoke() == true)
        {
            log("no station set and the cloud account holds none of the model looked for: waiting for the page's setup");
            return config.PollSec;
        }
        await _gate.WaitAsync(ct);
        long heldSince = time.GetTimestamp();
        try
        {
            // Again under the gate: a change saved while this poll waited for a mode change belongs to it as well.
            if (config.ChoiceGeneration != generation) return Dropped();
            _lastPollAt = now;
            // This decision applies whatever Auto the page asked a reading for: the request is spent.
            Volatile.Write(ref _autoAwaitsReading, false);
            Volatile.Write(ref _pollWanted, false);
            _flag = await flagReader.ReadOffPoolAsync(now);
            Interlocked.Increment(ref _planEpoch);
            var (d, status) = DecideAndRecord(reading, now);
            await RunActionsAsync(d, reading, now, ct);

            await StepModesAsync(now, ct);
            await WriteBatteryAsync(d, now, ct);
            await HibernateOrWakeAsync(d, reading, status, now, ct);
            return d.DelaySec;
        }
        finally
        {
            Signal();
            ReleaseGate(heldSince, "the poll");
        }
    }

    /// <summary>
    /// Every source switched off (design.md §4 No station): the decision's state is reset (a cut, a silence and the misses
    /// cleared; the page's mode kept), the last reading is forgotten and an armed wake task is disarmed. Nothing hibernates,
    /// switches eco or max, or steps the Auto rules: none of that runs without a poll. Idempotent; called when the last
    /// switch goes off and at each poll while all stay off.
    /// </summary>
    public async Task SourcesOffAsync(CancellationToken ct)
    {
        if (!config.SourcesOff) return;
        await _gate.WaitAsync(ct);
        long heldSince = time.GetTimestamp();
        try
        {
            var s = _state;
            bool cut = s.Cut || s.CutBeforeGap;
            if (cut || s.Silent || s.Misses > 0 || s.Level != Level.Ok || _last is not null)
            {
                _state = new StationState { Manual = s.Manual, ManualAt = s.ManualAt, ModePending = s.ModePending, ModeError = s.ModeError };
                SaveState();
                (_last, _lastAt, _drain, _battery) = (null, null, null, null);
                if (cut) onState?.CutEnded();
                log($"every reading source is switched off: the decision state is reset{(cut ? " (the cut is cleared)" : "")}");
            }
            if (wake is not null) await wake.SourcesOffAsync(time.GetLocalNow(), ct);
        }
        finally { ReleaseGate(heldSince, "sources off"); }
    }

    /// <summary>
    /// The hibernation counts as done (saved) right before shutdown runs, and goes back if it fails. Returns the fresh
    /// reading it took (and whether it was accepted), null when it took none or none answered.
    /// </summary>
    private async Task<(Reading Reading, bool Accepted)?> HibernateAsync(StationDecisionResult d, CancellationToken ct)
    {
        var now = time.GetLocalNow();
        bool killSwitch = HibernateOff;
        string? why = HibernateGuard.BeforeRead(d, killSwitch);
        if (KillSwitchHolds(killSwitch, why ?? "", now)) return null;
        Reading? fresh = null;
        if (why is null)
        {
            fresh = await reader.ReadAsync(ct);
            now = time.GetLocalNow();
            why = HibernateGuard.AfterRead(d, fresh, now, config);
            string rejected = fresh is null ? "" : StationDecision.Check(fresh, d.State, now, config);
            AddReading(now, fresh, StatusOf(fresh, rejected), rejected);
        }
        (Reading, bool)? taken = fresh is null ? null : (fresh, StationDecision.Check(fresh, d.State, now, config).Length == 0);
        if (why is not null) { AddEvent(now, RefusedKey, why); log($"hibernate: refused - {why}"); return taken; }
        // The wake first: once shutdown runs nothing after it may. A wake that cannot be armed never holds this back.
        if (wake is not null) await wake.BeforeHibernateAsync(now, fresh!.Soc, ct);
        AddEvent(now, HibernateKey, $"battery {Fmt(fresh!.Soc!.Value)} %, on battery");
        await RunHibernateAsync(now, ct);
        return taken;
    }

    /// <summary>The kill switch is checked on every poll, so removing the file is heard at once; only its event backs off. true = held.</summary>
    private bool KillSwitchHolds(bool killSwitch, string why, DateTimeOffset now)
    {
        if (!killSwitch)
        {
            _backoff.Succeeded(RefusedKey);
            return false;
        }
        if (!_backoff.Open(RefusedKey, now)) return true;
        var next = _backoff.Failed(RefusedKey, now);
        AddEvent(now, RefusedKey, $"{why} - said again {Clock(next)}");
        log($"hibernate: refused - {why}");
        return true;
    }

    /// <summary>
    /// The timer woke the PC during a cut (spec 4.1d, e): this poll's accepted reading is on battery at or under
    /// hibernateAt, or no reading was accepted for <c>wakeReadSec</c>. The first takes the fresh reading right before
    /// acting as every hibernation (the resume's agreement and warning delays are for a wake by hand); one on mains
    /// refuses it and ends what the wake owed. It hibernates again, the next wake armed. The kill switch and a dry run hold
    /// it as any hibernation. A wake by hand never comes here.
    /// </summary>
    private async Task RehibernateAsync(WakeStep step, CancellationToken ct)
    {
        var now = time.GetLocalNow();
        if (KillSwitchHolds(HibernateOff, "disabled by the kill switch", now)) return;
        double? soc = _state.LastSoc;
        if (step == WakeStep.LowOnBattery)
        {
            var fresh = await reader.ReadAsync(ct);
            now = time.GetLocalNow();
            string rejected = fresh is null ? "" : StationDecision.Check(fresh, _state, now, config);
            AddReading(now, fresh, StatusOf(fresh, rejected), rejected);
            if (HibernateGuard.Fresh(fresh, _state, now, config) is { } refused)
            {
                AddEvent(now, RefusedKey, $"{refused} (after the wake timer)");
                log($"hibernate: refused after the wake timer - {refused}");
                if (fresh is not null && rejected.Length == 0) await wake!.AfterPollAsync(now, fresh, true, ct);   // mains on ends what the wake owed
                return;
            }
            soc = fresh!.Soc;
        }
        await wake!.BeforeHibernateAsync(now, soc, ct);
        string why = RehibernateWhy(step, soc, wake.ReadWithin);
        AddEvent(now, HibernateKey, why);
        log($"hibernate: {why}");
        await RunHibernateAsync(now, ct);
    }

    private static string RehibernateWhy(WakeStep step, double? soc, TimeSpan readWithin) => step == WakeStep.LowOnBattery
        ? $"battery {Fmt(soc!.Value)} %, on battery, after the wake timer woke the PC"
        : $"no reading for {Minutes((int)readWithin.TotalSeconds)} after the wake timer woke the PC";

    private async Task RunHibernateAsync(DateTimeOffset now, CancellationToken ct)
    {
        var before = _state;
        Complete(StationAction.Hibernate, now);   // saved before the call: the PC may be gone before anything after it runs
        if (await hibernator.HibernateAsync(ct))
        {
            _backoff.Succeeded(HibernateKey);
            wake?.Hibernated(now);
            return;
        }
        _state = before;
        SaveState();
        if (config.DryRun)
        {
            // Not a failure, but backed off like one: no fresh reading and no event at the poll rate.
            var next = _backoff.Failed(HibernateKey, now);
            AddEvent(now, "hibernate-skipped", $"dry run - next try {Clock(next)}");
        }
        else Failed(HibernateKey, now, "shutdown /h");
    }

    private const string RefusedKey = "hibernate-refused";
    private const string HibernateKey = "hibernate";
    private const string ModeLiftKey = "mode-lift";
    private const int MissLogEvery = 15;

    /// <summary>
    /// The page's Auto / Eco / Max: the choice is saved at once and its command left to the service loop
    /// (<see cref="ApplyPendingAsync"/>), never to the request. Eco = the station's eco (and the <c>eco</c> action);
    /// Max = every mode lifted; Auto = the decision takes over, and an Eco of the page is lifted while there is no cut.
    /// The choice holds until the next observed mains change or Auto. Max or Eco pressed during a station emergency is
    /// refused (409); a command still waiting is dropped by an emergency hold (Eco included) and by an observed mains change.
    /// </summary>
    public async Task<ModeChange> SetModeAsync(ManualMode mode, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var now = time.GetLocalNow();
            // The battery levels apply always: Max overrides eco only, never a station emergency.
            // Eco is refused here too (power-mode.ps1 refuses it under an emergency): an accepted press would show Eco on the
            // page until the loop dropped it, with the refusal seen only a poll later.
            if (mode is ManualMode.Max or ManualMode.Eco && EmergencyHolds(await flagReader.ReadOffPoolAsync(now)))
            {
                string held = mode == ManualMode.Max ? MaxHeldBack : EcoHeldBack;
                AddEvent(now, "mode-refused", held);
                return new ModeChange(false, 409, held, _state.Manual, _state.ModePending);
            }
            bool liftEco = mode == ManualMode.Auto && _state.Manual == ManualMode.Eco && !_state.Cut;
            var before = _state.Manual;
            var waiting = _state.ModePending;
            _state = StationDecision.SetManual(_state, mode, now);
            _state.ModePending = mode != ManualMode.Auto || liftEco ? mode : null;
            _state.ModeError = "";
            SaveState();
            AddEvent(now, "mode", Lower(mode));
            // The latest press wins, never silently: the one it replaces before its command ran is on record.
            if (waiting is { } replaced && replaced != _state.ModePending)
            {
                string text = $"{Lower(replaced)} replaced by {Lower(mode)} before it ran";
                AddEvent(now, "mode-superseded", text);
                log($"mode: {text}");
            }
            // Auto after a pinned Max or Eco runs no command of its own: the battery rules decide, so the loop reads the
            // station now instead of at its minute. With nothing to poll (PollProblem) no reading comes, so none is awaited.
            bool autoAfterPin = mode == ManualMode.Auto && before != ManualMode.Auto && config.PollProblem is null;
            Volatile.Write(ref _autoAwaitsReading, autoAfterPin);
            if (autoAfterPin) Volatile.Write(ref _pollWanted, true);
            Signal();
            _wake.Release();
            _press.Release();
            return new ModeChange(true, 202, "accepted", _state.Manual, _state.ModePending);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Runs the command of a saved page choice, with the power-mode timeout and the normal backoff.</summary>
    public async Task ApplyPendingAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        long heldSince = time.GetTimestamp();
        try
        {
            if (_state.ModePending is not { } mode) return;
            var now = time.GetLocalNow();
            // Every attempt, retries included, re-checks the hold: no page choice ever lifts a station emergency, and the
            // page's Eco, which power-mode.ps1 refuses under an emergency, is dropped the same way instead of retried.
            var flag = await flagReader.ReadOffPoolAsync(now);
            if (EmergencyHolds(flag))
            {
                DropHeldChoice(mode, now);
                return;
            }
            // Unknown refuses: with the flag unreadable nobody knows whether an emergency is on, so nothing is lifted. The
            // lift stays pending and is tried again with the normal backoff.
            if (mode != ManualMode.Eco && flag is null)
            {
                RefuseLiftUnreadable(mode, now);
                return;
            }
            string key = mode == ManualMode.Eco ? "mode-eco" : ModeLiftKey;
            ActionResult? r = mode == ManualMode.Eco
                ? await GatedAsync(key, now, () => actions.StationEcoAsync(ct))
                : await GatedAsync(key, now, () => actions.LiftAsync(ct));
            if (r is null) { BackingOff(mode, key); return; }
            if (!r.Ok && !r.DryRun) { _modeFailure[key] = r.LastLine; _state.ModeError = $"{mode}: {r.LastLine}"; SaveState(); return; }
            _modeFailure.Remove(key);
            // The page shows the flag the command wrote now, not the poll's of up to a minute ago.
            _flag = await flagReader.ReadOffPoolAsync(time.GetLocalNow());
            Interlocked.Increment(ref _planEpoch);   // the plan may have changed
            if (r.Ok) onState?.Enter(mode == ManualMode.Eco ? StateActions.Eco : StateActions.Normal);
            _state.ModePending = null;
            _state.ModeError = "";
            SaveState();
            AddEvent(now, "mode-applied", Lower(mode) + (r.DryRun ? " (dry run)" : ""));
        }
        finally
        {
            Signal();
            ReleaseGate(heldSince, "the mode change");
        }
    }

    /// <summary>An emergency holds: the page choice is dropped with its reason. Under the gate.</summary>
    private void DropHeldChoice(ManualMode mode, DateTimeOffset now)
    {
        if (_state.Manual == mode && mode != ManualMode.Auto) _state = StationDecision.SetManual(_state, ManualMode.Auto, now);
        _state.ModePending = null;
        _state.ModeError = mode switch { ManualMode.Max => MaxHeldBack, ManualMode.Eco => EcoHeldBack, _ => AutoLiftHeldBack };
        SaveState();
        AddEvent(now, "mode-refused", _state.ModeError);
    }

    /// <summary>A lift with the flag unreadable: refused, kept pending and retried with the backoff. Under the gate.</summary>
    private void RefuseLiftUnreadable(ManualMode mode, DateTimeOffset now)
    {
        if (!_backoff.Open(ModeLiftKey, now)) { BackingOff(mode, ModeLiftKey); return; }
        _state.ModeError = $"{mode}: {FlagUnreadable}";
        _modeFailure[ModeLiftKey] = FlagUnreadable;
        SaveState();
        Failed(ModeLiftKey, now, FlagUnreadable);
    }

    private static string Lower(ManualMode mode) => mode.ToString().ToLowerInvariant();

    /// <summary>A poll or a mode change holding the gate past this is logged: a stall is seen in service.log, not guessed.</summary>
    internal static readonly TimeSpan SlowGate = TimeSpan.FromSeconds(20);

    private void ReleaseGate(long heldSince, string holder)
    {
        var held = time.GetElapsedTime(heldSince);
        _gate.Release();
        if (held > SlowGate) log($"slow: {holder} held the station gate for {((int)held.TotalSeconds).ToString(CultureInfo.InvariantCulture)} s");
    }

    /// <summary>
    /// Applies each page choice as it is saved, beside the poll loop: a station read runs outside the gate, so a press never
    /// waits for Bluetooth (only for a poll's own decision and commands, which hold the gate, the single writer of the state
    /// and of the switch's calls). Retries after a failure stay with the poll loop's backoff. Ends on cancellation.
    /// </summary>
    public async Task RunPressesAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await _press.WaitAsync(ct);
            Interlocked.Increment(ref _planEpoch);
            try { await ApplyPendingAsync(ct); }
            catch (Exception e) when (e is not OperationCanceledException) { log($"mode change failed: {e.GetType().Name}: {e.Message}"); }
        }
        ct.ThrowIfCancellationRequested();   // ends as the wait above would: cancelled, never a normal return
    }

    /// <summary>The last failure of each mode command, for a press made while its backoff is closed.</summary>
    private readonly Dictionary<string, string> _modeFailure = new(StringComparer.Ordinal);

    /// <summary>A press while the command's backoff is closed: the last failure and the retry time stay in view, never a silent "applying". Under the gate.</summary>
    private void BackingOff(ManualMode mode, string key)
    {
        if (_backoff.NextAt(key) is not { } next) return;
        _state.ModeError = $"{mode}: {(_modeFailure.TryGetValue(key, out var last) ? last : "failed")} - retry at {Clock(next)}";
        SaveState();
    }

    private long _planEpoch;
    /// <summary>Moves on each poll and each applied page choice: the page's active plan is read again after it moves.</summary>
    public long PlanEpoch => Interlocked.Read(ref _planEpoch);

    /// <summary>Waits until <paramref name="wait"/> passes or a page choice arrives.</summary>
    public async Task WaitForWorkAsync(TimeSpan wait, CancellationToken ct)
    {
        if (wait > TimeSpan.Zero) await _wake.WaitAsync(wait, ct);
    }

    private bool _pollWanted;
    private bool _autoAwaitsReading;

    /// <summary>true once after an Auto that waits for the battery rules: the loop polls now instead of at its minute.</summary>
    public bool TakePollRequest() => Interlocked.Exchange(ref _pollWanted, false);

    /// <summary>Auto was pressed after a pinned Max or Eco and no poll has decided since.</summary>
    public bool AutoAwaitsReading => Volatile.Read(ref _autoAwaitsReading);

    /// <summary>The last failure of a page choice's command, "" when none.</summary>
    public string ModeError => _state.ModeError;
    public const string MaxHeldBack = "Max held back: battery emergency";
    public const string AutoLiftHeldBack = "Auto: eco not lifted: battery emergency";
    public const string EcoHeldBack = "Eco held back: battery emergency";
    public const string FlagUnreadable = "the power-mode flag is unreadable - nothing lifted";

    /// <summary>An emergency is on (the flag says so) or the station's emergency level is reached in this cut.</summary>
    public bool EmergencyHolds(PowerModeFlag? flag) => string.Equals(flag?.Mode, "emergency", StringComparison.Ordinal) || StationEmergency;

    /// <summary>The station's emergency level is reached in the cut that is on now.</summary>
    private bool StationEmergency => _state.Cut && _state.Reached[(int)LevelStep.Emergency];

    public void Compact()
    {
        int folded = store.Compact(time.GetLocalNow(), config.RawRetentionDays);
        if (folded > 0) log($"storage: {folded} raw rows folded into 5-minute aggregates");
    }
}
