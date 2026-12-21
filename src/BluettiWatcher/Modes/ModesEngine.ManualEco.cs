using System.Globalization;
using BluettiWatcher.Modes.Modules;
using BluettiWatcher.PowerMode;

namespace BluettiWatcher.Modes;

/// <summary>
/// The manual eco with an end (<c>power-mode eco</c>): a manual selection of Eco that expires to Auto. The command asks for
/// it; one written past the service (it was down, or an older command line) is taken over: its end becomes the selection's,
/// its debt is settled, so the engine stays the one writer of the plan, the GPU limit and the flag.
/// </summary>
internal sealed partial class ModesEngine
{
    /// <summary>The pause after a settled flag that still owes something (a GPU limit that could not be set).</summary>
    private static readonly TimeSpan SettlePause = TimeSpan.FromMinutes(5);

    /// <summary>A timer is never asked for more: past it the end is armed again (an end days ahead is a clock step).</summary>
    private static readonly TimeSpan MaxTimer = TimeSpan.FromDays(1);

    /// <summary>The flag as the last take-over read it; null = unreadable.</summary>
    private PmFlag? _flagSeen;
    /// <summary>The direct eco already turned into the selection: not again when only its settling failed.</summary>
    private string _takenEco = "";
    private DateTimeOffset _settleAfter;
    /// <summary>What the flag write after a manual eco's end or off leaves as it is.</summary>
    private FlagGuard _endGuard;
    /// <summary>The station's emergency was switched off by hand: it is not written again.</summary>
    private bool _emergencyLifted;
    private ITimer? _endTimer;
    private Task _endPass = Task.CompletedTask;

    /// <summary>The end timer's last pass: done once its decision is applied.</summary>
    public Task EndPass => Volatile.Read(ref _endPass);

    /// <summary>
    /// Takes over what a direct eco left, and ends an eco whose timer never fired (the PC slept), before the first poll and
    /// while nothing polls; nothing left = nothing done.
    /// </summary>
    public async Task TakeOverDirectEcoAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (await TakeOverAsync(ct) || _settings.Selection.Until <= time.GetUtcNow()) await ReconcileAsync(ct);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Eco until <paramref name="until"/>, then Auto; (0, "") = done · else (HTTP status, why). An Eco picked on the page has
    /// no end and keeps none; an emergency refuses it.
    /// </summary>
    public Task<(int Status, string Error)> EcoUntilAsync(DateTimeOffset until, CancellationToken ct) => ChangeAsync(s =>
    {
        var now = time.GetUtcNow();
        if (until <= now || until > now + Selection.MaxEco) return (s, "400:until must lie in the next 25 hours");
        if (_emergency || _flagSeen is { Raw: "emergency" }) return (s, "409:eco not set: emergency is stricter; run off first");
        return (HeldEco(s.Selection) ? s : s with { Selection = s.Selection.Held(BuiltInModes.Eco, until, _flagSeen is { OffByHand: true } off ? off.RawSince : null) }, "");
    }, ct);

    /// <summary>
    /// The manual eco with an end released to Auto (any other selection stays): <paramref name="endOf"/> null = <c>off</c>; a
    /// time = that end is due, as is any end already past. Settings that cannot be saved never keep the machine in eco.
    /// </summary>
    public Task<(int Status, string Error)> ReleaseEcoAsync(DateTimeOffset? endOf, CancellationToken ct) => ChangeAsync(s =>
    {
        bool due = endOf is null || s.Selection.Until <= time.GetUtcNow() || PmFlag.SameEnd(s.Selection.Until, endOf);
        if (!s.Selection.TimedEco || !due) return (s, "");
        _endGuard = endOf is null ? FlagGuard.NewEmergency : FlagGuard.NewOrManualEmergency;
        return (s with { Selection = s.Selection.Released() }, "");
    }, ct, mustSave: false);

    /// <summary>
    /// A station emergency the flag lost to a word of the service (written in the moment the station switched it on, which it
    /// does once) is written again; one switched off by hand is not.
    /// </summary>
    private async Task KeepEmergencyAsync(CancellationToken ct)
    {
        if (_flagSeen is not { } f) return;
        if (!_emergency || f is { Raw: "emergency" })
        {
            _emergencyLifted = false;
            return;
        }
        if (f.OffByHand) _emergencyLifted = true;
        if (_emergencyLifted || !f.ByService) return;
        string why = await flag.WriteAsync(new FlagWordWrite(FlagWord.Emergency, Guard: FlagGuard.OnlyOverTheService), ct);
        log(why.Length == 0 ? "modes: the station's emergency is in the flag again" : $"modes: the station's emergency is not in the flag: {why}");
    }

    /// <summary>Eco picked on the page or in the tray: held until Auto, never replaced or ended by a manual eco's end.</summary>
    private static bool HeldEco(Selection s) =>
        s is { Kind: SelectionKind.Manual, Until: null } && string.Equals(s.ManualModeId, BuiltInModes.Eco, StringComparison.Ordinal);

    /// <summary>What was typed past the service since the last pass becomes the engine's; true = something was. The caller holds the gate.</summary>
    private async Task<bool> TakeOverAsync(CancellationToken ct)
    {
        _flagSeen = await flag.ReadAsync(ct);
        if (_flagSeen is not { } f) return false;
        // An emergency switched on by hand keeps the machine as it is until its own off.
        if (f is { Raw: "emergency" } && !string.Equals(f.Source, "station", StringComparison.Ordinal)) return false;
        bool took = TakeSelection(f);
        if (await LetGoReturnedAsync(f, ct)) took = true;
        if (f.DirectEcoUntil is null && !f.Owes) return took;
        if (!took && time.GetUtcNow() < _settleAfter) return false;
        var plan = f.PrevPlan.Length == 0 ? DebtStep.Keep : StepOf(await _reconciler.HoldsAsync(PowerPlanModule.ActivePlanKey, ct));
        var gpu = DebtStep.Keep;
        if (f.PrevGpuLimitW is { } watts)
        {
            gpu = StepOf(await _reconciler.HoldsAsync(GpuPowerLimitModule.FirstGpuKey, ct));
            // The engine's own way first: with the admin broker the switch's elevated GPU tasks are gone.
            if (gpu == DebtStep.Pay && await _reconciler.SetAsync(BuiltInModes.GpuLimitType, GpuPowerLimitModule.FirstGpu(watts), ct)) gpu = DebtStep.Drop;
        }
        string why = await flag.SettleAsync(f, plan, gpu, ct);
        if (why.Length > 0)
        {
            log($"modes: the direct eco's flag is not settled yet: {why}");
            return took;
        }
        _settleAfter = time.GetUtcNow() + SettlePause;
        _flagWritten = null;
        return true;
    }

    /// <summary>
    /// An end or off past the engine (the service was down) during its eco: what it returned is Eco's to apply again while
    /// Eco is the mode, and the flag is written again; true = there was some.
    /// </summary>
    private async Task<bool> LetGoReturnedAsync(PmFlag f, CancellationToken ct)
    {
        if (f is not { Raw: "normal", At: { } endedAt } || string.Equals(f.By, "station", StringComparison.Ordinal)) return false;
        // The flag's times are whole seconds.
        bool plan = await _reconciler.LetGoReturnedAsync(PowerPlanModule.ActivePlanKey, BuiltInModes.Eco, endedAt.AddSeconds(1), ct);
        bool gpu = await _reconciler.LetGoReturnedAsync(GpuPowerLimitModule.FirstGpuKey, BuiltInModes.Eco, endedAt.AddSeconds(1), ct);
        if (plan || gpu) _flagWritten = null;
        return plan || gpu;
    }

    /// <summary>Owned and as written: the journal restores it, the flag's debt goes. Not the engine's: paid. Unknown: kept.</summary>
    private static DebtStep StepOf(bool? held) => held switch
    {
        true => DebtStep.Drop,
        false => DebtStep.Pay,
        null => DebtStep.Keep,
    };

    /// <summary>A direct eco's end, or a direct <c>off</c>, into the selection; true = this flag is new to the engine.</summary>
    private bool TakeSelection(PmFlag f)
    {
        var now = time.GetUtcNow();
        var sel = _settings.Selection;
        // An off the flag held before this eco was chosen is not its end; times do not decide (a clock can step back).
        if (sel.TimedEco && f.OffByHand && (_flagWritten is { Word: FlagWord.Eco } || !string.Equals(f.RawSince, sel.OffBefore, StringComparison.Ordinal)))
        {
            Select(sel.Released(), "the manual eco was ended by power-mode off");
            return true;
        }
        if (f.DirectEcoUntil is not { } until) return false;
        string eco = $"{(f.Replaced?.Since ?? f.RawSince)}|{(f.Replaced?.Until ?? f.Until)}";
        if (string.Equals(eco, _takenEco, StringComparison.Ordinal)) return false;
        _takenEco = eco;
        if (until > now + Selection.MaxEco) log("modes: an eco ending more than a day ahead is dropped (a clock step, or not the command's)");
        else if (until > now && !HeldEco(sel))
            Select(sel.Held(BuiltInModes.Eco, until), $"the manual eco until {TimeZoneInfo.ConvertTime(until, time.LocalTimeZone).ToString("HH:mm", CultureInfo.InvariantCulture)} is taken over");
        return true;
    }

    private void Select(Selection selection, string said)
    {
        _settings = _settings with { Selection = selection };
        SaveQuietly();
        log($"modes: {said}");
    }

    /// <summary>The timer at the manual eco's end: the flag's readers stop hearing that eco at that instant, whatever the poll does.</summary>
    private void ArmEnd()
    {
        _endTimer?.Dispose();
        _endTimer = null;
        if (!_settings.Selection.TimedEco || _settings.Selection.Until is not { } until) return;
        var due = until - time.GetUtcNow();
        _endTimer = time.CreateTimer(_ => Volatile.Write(ref _endPass, EndDueAsync()), null, TimeSpan.FromTicks(Math.Clamp(due.Ticks, 0, MaxTimer.Ticks)), Timeout.InfiniteTimeSpan);
    }

    private async Task EndDueAsync()
    {
        try
        {
            await _gate.WaitAsync(_lifetime.Token);
            try
            {
                await TakeOverAsync(_lifetime.Token);
                await ReconcileAsync(_lifetime.Token);
            }
            finally { _gate.Release(); }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { log("modes: the manual eco's end is left to the next start"); }
        // The timer's thread has no caller to tell: the next poll tries again.
        catch (Exception e) when (e is not OutOfMemoryException) { log($"modes: the manual eco's end failed: {e.GetType().Name}: {e.Message}"); }
    }
}
