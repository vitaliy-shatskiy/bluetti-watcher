using System.Globalization;
using System.Text.Json.Nodes;

namespace BluettiWatcher.Modes;

/// <summary>
/// Brings the machine to the active mode and answers for every write it makes. Per resource: read; a failed read writes
/// nothing and claims nothing; already equivalent = satisfied (nothing to undo); else Prepared(before, target) is journaled,
/// the module writes and reads back, and Applied(written) is journaled. A resource is ours only while it still reads what
/// we wrote: leaving a mode restores the baseline only then, and a resource the person changed is let go (relinquished),
/// or re-applied when its action has <see cref="ModeAction.Enforce"/>. A failed restore is retried on later passes, at most
/// <see cref="MaxRestoreTries"/> times. One action failing never stops the others. Single writer: the engine calls it under
/// its own lock. Dry run (<paramref name="dryRun"/> set): no write or restore reaches a module; each is logged through it
/// and remembered, and that memory answers the reads of the resource while it is owned, so later passes see their own
/// writes and nothing reads as changed by hand. Once let go it answers only while the machine still reads what it did
/// before the first spared write: a hand change since is what the next entry finds. A module whose read is the admin
/// broker's work (<see cref="IChecksOnTransition"/>) is never read in a dry run.
/// </summary>
internal sealed class ModeReconciler(ModuleRegistry registry, ModeJournal journal, TimeProvider time, Action<string, string>? onEvent = null,
    Action<string>? dryRun = null)
{
    /// <summary>
    /// Dry run: what each resource would read after the writes it was spared, the journaled ones included, and what the
    /// machine read before the first of them.
    /// </summary>
    private readonly Dictionary<string, (JsonNode? Value, JsonNode? Machine)> _dryValues = new(StringComparer.Ordinal);

    public const int MaxRestoreTries = 3;
    /// <summary>The longest pause between two tries of a write that keeps failing (1, 2, 4 ... minutes up to this).</summary>
    public static readonly TimeSpan MaxRetryPause = TimeSpan.FromMinutes(30);

    /// <summary>Writes that failed in this activation: not tried again before <c>RetryAt</c>.</summary>
    private readonly Dictionary<string, (int Fails, DateTimeOffset RetryAt, string Error)> _failing = new(StringComparer.Ordinal);
    /// <summary>Keys whose failure was alerted in this activation: one action-failed per mode entry and resource.</summary>
    private readonly HashSet<string> _alerted = new(StringComparer.Ordinal);

    private readonly Dictionary<string, OwnedResource> _owned = new(StringComparer.Ordinal);
    /// <summary>Keys the person took over during this activation: not written again until the mode is entered anew.</summary>
    private readonly HashSet<string> _relinquished = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ResourceStatus> _restores = new(StringComparer.Ordinal);
    /// <summary>Per type: the last answer; a "no" is asked again after <c>RetryAt</c>, the pause growing as a failing write's.</summary>
    private readonly Dictionary<string, (ModuleAvailability Answer, int Fails, DateTimeOffset RetryAt)> _available = new(StringComparer.Ordinal);
    /// <summary>Owned keys a reboot reset since their write, not read since the restart: a different read is no hand change.</summary>
    private readonly HashSet<string> _rebooted = new(StringComparer.Ordinal);
    /// <summary>Statuses of <see cref="IChecksOnTransition"/> resources settled in this activation: not read again until the mode changes.</summary>
    private readonly Dictionary<string, (ActionStatus, string)> _checked = new(StringComparer.Ordinal);
    private string? _activeModeId;
    private volatile ReconcileSnapshot _snapshot = ReconcileSnapshot.Empty;

    public ReconcileSnapshot Snapshot => _snapshot;
    public IReadOnlyDictionary<string, OwnedResource> Owned => _owned;
    public string? ActiveModeId => _activeModeId;

    /// <summary>
    /// Rebuilds ownership from the journal, before any new write. A token resource (a pause, a hold) written before
    /// <paramref name="bootAt"/> did not survive the reboot and is let go; one the reboot resets (<see cref="IResetByReboot"/>)
    /// stays owned and is written again if it reads different; persistent resources stay owned and are checked against what
    /// they read on the next pass.
    /// </summary>
    public void Replay(IReadOnlyList<JournalRecord> records, DateTimeOffset bootAt)
    {
        ArgumentNullException.ThrowIfNull(records);
        _owned.Clear();
        _rebooted.Clear();
        foreach (var r in records) ReplayRecord(r);
        // a resource of a type this build removed has no module left to restore it with: let go, never a restore failure
        foreach (var own in _owned.Values.Where(o => RetiredActions.TypeIds.Contains(o.TypeId)).ToList())
            Close(own, JournalKind.Dropped, "the action type was removed");
        foreach (var own in _owned.Values.Where(o => o.At < bootAt).ToList())
        {
            if (!registry.TryGet(own.TypeId, out var m)) continue;
            if (m.Descriptor.Restoration == RestorationClass.Token) Close(own, JournalKind.Relinquished, "runtime state did not survive the reboot");
            else if (m is IResetByReboot reset && reset.ResetByReboot(own.Key)) _rebooted.Add(own.Key);
        }
        if (dryRun is not null) RememberOwned();
        foreach (var own in _owned.Values.Where(o => o.Applied))
        {
            if (registry.TryGet(own.TypeId, out var m) && m is IRecallsWrites recalls) recalls.Recall(own.Key, Clone(own.Target));
        }
    }

    /// <summary>Dry run: each owned resource reads as what the journal says was written to it.</summary>
    private void RememberOwned()
    {
        foreach (var own in _owned.Values)
        {
            var value = own.Applied ? own.Written : own.Target;
            _dryValues[own.Key] = (Clone(value), Clone(value));
        }
    }

    /// <summary>One journal record folded into the ownership <see cref="Replay"/> rebuilds.</summary>
    private void ReplayRecord(JournalRecord r)
    {
        switch (r.Kind)
        {
            case JournalKind.ModeEntered: _activeModeId = r.ModeId; break;
            case JournalKind.Prepared:
                bool prior = _owned.TryGetValue(r.Key, out var was) && was.Applied;
                _owned[r.Key] = new OwnedResource
                {
                    Key = r.Key, TypeId = r.TypeId, ModeId = r.ModeId, Before = Clone(r.Before), Target = Clone(r.Value),
                    PriorWritten = prior ? Clone(was!.Written) : null, HadPrior = prior, At = r.At,
                };
                break;
            case JournalKind.Applied:
                if (_owned.TryGetValue(r.Key, out var own))
                    _owned[r.Key] = own with { ModeId = r.ModeId, Written = Clone(r.Value), Applied = true, HadPrior = false, PriorWritten = null, RestoreTries = 0, At = r.At };
                break;
            case JournalKind.RestoreFailed:
                if (r.Final) _owned.Remove(r.Key);
                else if (_owned.TryGetValue(r.Key, out var failing)) _owned[r.Key] = failing with { RestoreTries = failing.RestoreTries + 1 };
                break;
            default: _owned.Remove(r.Key); break;   // relinquished, restored, dropped
        }
    }

    /// <summary>One pass towards <paramref name="target"/>: settle open writes, restore what the last mode left, apply this one.</summary>
    public async Task ReconcileAsync(Mode target, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!string.Equals(_activeModeId, target.Id, StringComparison.Ordinal)) EnterMode(target.Id);
        foreach (var own in _owned.Values.Where(o => !o.Applied).ToList()) await SettleAsync(own, ct);

        var wanted = new Dictionary<string, (int Action, IActionModule Module, ResourceIntent Intent, bool Enforce)>(StringComparer.Ordinal);
        var perAction = new List<(int Index, string TypeId, List<(ActionStatus, string)> Keys)>();
        // Types the mode wants but cannot run now: what they own is neither restored nor given up while the mode holds.
        var held = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < target.Actions.Count; i++)
        {
            var a = target.Actions[i];
            if (!a.Enabled) continue;
            var keys = new List<(ActionStatus, string)>();
            perAction.Add((i, a.TypeId, keys));
            if (!await ExpandActionAsync(i, a, wanted, keys, ct)) held.Add(a.TypeId);
        }

        foreach (var own in _owned.Values.Where(o => !wanted.ContainsKey(o.Key) && !held.Contains(o.TypeId)).ToList()) await RestoreAsync(own, ct);

        foreach (var (key, w) in wanted)
        {
            if (w.Module is IChecksOnTransition && _checked.TryGetValue(key, out var kept))
            {
                perAction.First(p => p.Index == w.Action).Keys.Add(kept);
                continue;
            }
            var status = await ApplyAsync(target.Id, w.Module, w.Intent, w.Enforce, ct);
            if (w.Module is IChecksOnTransition && status.Item1 is not (ActionStatus.Failed or ActionStatus.Unknown)) _checked[key] = status;
            perAction.First(p => p.Index == w.Action).Keys.Add(status);
        }
        _snapshot = new ReconcileSnapshot(target.Id,
            [.. perAction.Select(p => WithCode(Aggregate(p.Index, p.TypeId, p.Keys)))],
            [.. _restores.Values.OrderBy(r => r.Key, StringComparer.Ordinal)]);
    }

    /// <summary>
    /// Whether the engine owns <paramref name="key"/> and it still reads what the engine wrote; null = unknown (an open
    /// write, a failed read).
    /// </summary>
    public async Task<bool?> HoldsAsync(string key, CancellationToken ct)
    {
        if (!_owned.TryGetValue(key, out var own)) return false;
        if (!own.Applied || !registry.TryGet(own.TypeId, out var m)) return null;
        var read = await ReadAsync(m, key, ct);
        return read.Ok ? Same(m, key, read.Value, own.Written) : null;
    }

    /// <summary>
    /// A resource of <paramref name="modeId"/> that a power-mode end or off at <paramref name="endedAt"/> returned past the
    /// engine is let go, so the next pass applies it as new: true = it was. That return is not a person's change.
    /// </summary>
    public async Task<bool> LetGoReturnedAsync(string key, string modeId, DateTimeOffset endedAt, CancellationToken ct)
    {
        if (!_owned.TryGetValue(key, out var own) || own.At >= endedAt || !string.Equals(own.ModeId, modeId, StringComparison.Ordinal)) return false;
        if (await HoldsAsync(key, ct) is not false) return false;
        Close(own, JournalKind.Dropped, "returned by a power-mode end or off");
        return true;
    }

    /// <summary>One write outside any mode, owned by nobody (a direct eco's debt paid): true = the module set it.</summary>
    public async Task<bool> SetAsync(string typeId, ResourceIntent intent, CancellationToken ct) =>
        registry.TryGet(typeId, out var m) && (await ModuleWriteAsync(m, intent, "set", null, ct)).Ok;

    /// <summary>A new activation: journaled, and what the last one learnt is forgotten except restores still failing.</summary>
    private void EnterMode(string modeId)
    {
        journal.Append(new JournalRecord { At = time.GetUtcNow(), Kind = JournalKind.ModeEntered, ModeId = modeId });
        _activeModeId = modeId;
        _relinquished.Clear();
        _failing.Clear();
        _alerted.Clear();
        _available.Clear();
        _checked.Clear();
        foreach (var key in _restores.Where(kv => kv.Value.Status != ActionStatus.RestoreFailed || !_owned.ContainsKey(kv.Key)).Select(kv => kv.Key).ToList())
            _restores.Remove(key);
    }

    /// <summary>
    /// Action <paramref name="index"/>'s resources added to <paramref name="wanted"/>; what stops it lands in <paramref name="keys"/>.
    /// False = its module cannot run now.
    /// </summary>
    private async Task<bool> ExpandActionAsync(int index, ModeAction a, Dictionary<string, (int Action, IActionModule Module, ResourceIntent Intent, bool Enforce)> wanted,
        List<(ActionStatus, string)> keys, CancellationToken ct)
    {
        if (await AvailabilityAsync(a.TypeId, ct) is { Available: false } no) { keys.Add((ActionStatus.Unsupported, no.Reason)); return false; }
        registry.TryGet(a.TypeId, out var module);
        IReadOnlyList<ResourceIntent> intents;
        try { intents = module.Expand(a.Settings); }
        catch (Exception e) when (e is not OperationCanceledException) { keys.Add((ActionStatus.Failed, $"settings: {e.Message}")); return true; }
        foreach (var intent in intents)
        {
            if (wanted.TryGetValue(intent.Key, out var first))
                keys.Add((ActionStatus.Failed, $"{intent.Key} is already set by action {(first.Action + 1).ToString(CultureInfo.InvariantCulture)}"));
            else wanted[intent.Key] = (index, module, intent, a.Enforce);
        }
        return true;
    }

    /// <summary>A "yes" holds for the activation; a "no" is asked again after a pause, so a probe that fails late (nvidia-smi, DDC) never runs at every poll.</summary>
    private async Task<ModuleAvailability> AvailabilityAsync(string typeId, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (_available.TryGetValue(typeId, out var known) && (known.Answer.Available || now < known.RetryAt)) return known.Answer;
        ModuleAvailability a;
        if (!registry.TryGet(typeId, out var m)) a = ModuleAvailability.No($"unknown action type {typeId}");
        else
        {
            try { a = await m.AvailableAsync(ct); }
            catch (Exception e) when (e is not OperationCanceledException) { a = ModuleAvailability.No(e.Message); }
        }
        int fails = a.Available ? 0 : known.Fails + 1;
        _available[typeId] = (a, fails, a.Available ? now : now + RetryPause(fails));
        return a;
    }

    /// <summary>The pause after the <paramref name="fails"/>-th failure in a row: 1, 2, 4 ... minutes up to <see cref="MaxRetryPause"/>.</summary>
    private static TimeSpan RetryPause(int fails) => TimeSpan.FromMinutes(Math.Min(MaxRetryPause.TotalMinutes, Math.Pow(2, Math.Min(fails - 1, 16))));

    /// <summary>An action that cannot run carries its module's reason code, for the page to word.</summary>
    private ActionReport WithCode(ActionReport r) =>
        r.Status == ActionStatus.Unsupported && _available.TryGetValue(r.TypeId, out var a) && a.Answer.Code is not null ? r with { Code = a.Answer.Code } : r;

    /// <summary>The most telling status of an action's resources wins: a failure over a hand change over an unknown.</summary>
    private static ActionReport Aggregate(int index, string typeId, List<(ActionStatus Status, string Detail)> keys)
    {
        ActionStatus[] order = [ActionStatus.Unsupported, ActionStatus.Failed, ActionStatus.Relinquished, ActionStatus.Unknown, ActionStatus.Applied, ActionStatus.Satisfied];
        foreach (var s in order)
            if (keys.FirstOrDefault(k => k.Status == s) is { Detail: not null } hit) return new ActionReport(index, typeId, s, hit.Detail);
        return new ActionReport(index, typeId, ActionStatus.Satisfied, "");
    }

    /// <summary>A write prepared with no outcome: what the resource reads now says whether it took.</summary>
    private async Task SettleAsync(OwnedResource own, CancellationToken ct)
    {
        if (!registry.TryGet(own.TypeId, out var m)) return;
        var read = await ReadAsync(m, own.Key, ct);
        if (!read.Ok) return;   // still unknown: kept open, nothing written over it
        if (Same(m, own.Key, read.Value, own.Target)) Record(own, read.Value, own.ModeId);
        else if (own.HadPrior && Same(m, own.Key, read.Value, own.PriorWritten)) Record(own, read.Value, own.ModeId);
        else if (Same(m, own.Key, read.Value, own.Before)) Close(own, JournalKind.Dropped, "the write did not take");
        else Close(own, JournalKind.Relinquished, "changed while the write was open");
    }

    private async Task<(ActionStatus, string)> ApplyAsync(string modeId, IActionModule m, ResourceIntent intent, bool enforce, CancellationToken ct)
    {
        string key = intent.Key;
        if (_relinquished.Contains(key)) return (ActionStatus.Relinquished, $"{key} changed by hand");
        if (_failing.TryGetValue(key, out var failing) && time.GetUtcNow() < failing.RetryAt)
            return (ActionStatus.Failed, $"{key}: {failing.Error} - next try at {failing.RetryAt.ToString("HH:mm", CultureInfo.InvariantCulture)} UTC");
        var read = await ReadAsync(m, key, ct);
        if (!read.Ok) return (ActionStatus.Failed, $"{key}: {read.Error}");
        if (_owned.TryGetValue(key, out var own) && await ApplyOwnedAsync(modeId, m, intent, enforce, own, read.Value, ct) is { } settled)
            return settled;
        if (Same(m, key, read.Value, intent.Target)) return (ActionStatus.Satisfied, "");
        return await WriteAsync(modeId, m, intent, read.Value, null, ct);
    }

    /// <summary>A resource already owned: its status · null = let go by the last mode, so it is applied as a new one.</summary>
    private async Task<(ActionStatus, string)?> ApplyOwnedAsync(string modeId, IActionModule m, ResourceIntent intent, bool enforce, OwnedResource own, JsonNode? current, CancellationToken ct)
    {
        string key = intent.Key;
        if (!own.Applied) return (ActionStatus.Unknown, $"{key}: an earlier write is not settled");
        bool sameMode = string.Equals(own.ModeId, modeId, StringComparison.Ordinal);
        bool rebooted = _rebooted.Remove(key);   // only the first read after the restart: a change after it is a person's
        if (Same(m, key, current, own.Written))
        {
            if (Same(m, key, own.Written, intent.Target))
            {
                if (!sameMode) Record(own, own.Written, modeId);   // the new mode takes over the write and its baseline
                return (ActionStatus.Applied, "");
            }
            return await WriteAsync(modeId, m, intent, own.Before, own, ct);
        }
        if ((sameMode && enforce) || rebooted) return await WriteAsync(modeId, m, intent, own.Before, own, ct);
        Close(own, JournalKind.Relinquished, "changed by hand");
        if (!sameMode) return null;
        _relinquished.Add(key);
        onEvent?.Invoke("mode-drift", $"{key} changed by hand: left as it is");
        return (ActionStatus.Relinquished, $"{key} changed by hand");
    }

    private async Task<(ActionStatus, string)> WriteAsync(string modeId, IActionModule m, ResourceIntent intent, JsonNode? before, OwnedResource? prior, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        journal.Append(new JournalRecord { At = now, Kind = JournalKind.Prepared, ModeId = modeId, TypeId = m.Descriptor.TypeId, Key = intent.Key, Before = Clone(before), Value = Clone(intent.Target) });
        var open = new OwnedResource
        {
            Key = intent.Key, TypeId = m.Descriptor.TypeId, ModeId = modeId, Before = Clone(before), Target = Clone(intent.Target),
            PriorWritten = Clone(prior?.Written), HadPrior = prior is not null, At = now,
        };
        _owned[intent.Key] = open;
        var res = await ModuleWriteAsync(m, intent, "set", before, ct);
        if (!res.Ok)
        {
            // Each failure doubles the pause before the next try: a write that cannot succeed costs a few journal lines
            // an hour, not two a poll.
            int fails = _failing.TryGetValue(intent.Key, out var was) ? was.Fails + 1 : 1;
            _failing[intent.Key] = (fails, now + RetryPause(fails), res.Error);
            if (_alerted.Add(intent.Key)) onEvent?.Invoke("action-failed", $"{intent.Key}: {res.Error}");
            return (ActionStatus.Failed, $"{intent.Key}: {res.Error}");   // stays open: the next pass reads what it did
        }
        _failing.Remove(intent.Key);
        _alerted.Remove(intent.Key);
        Record(open, res.ReadBack, modeId);
        return Same(m, intent.Key, res.ReadBack, intent.Target)
            ? (ActionStatus.Applied, "")
            : (ActionStatus.Failed, $"{intent.Key}: reads {Text(res.ReadBack)} after writing {Text(intent.Target)}");
    }

    private async Task RestoreAsync(OwnedResource own, CancellationToken ct)
    {
        if (!own.Applied)
        {
            _restores[own.Key] = new ResourceStatus(own.Key, own.TypeId, ActionStatus.Unknown, "an earlier write is not settled");
            return;
        }
        if (!registry.TryGet(own.TypeId, out var m)) { RestoreFailed(own, $"unknown action type {own.TypeId}"); return; }
        if (m.Descriptor.Restoration == RestorationClass.Irreversible) { Close(own, JournalKind.Dropped, "irreversible"); return; }
        var read = await ReadAsync(m, own.Key, ct);
        if (!read.Ok) { RestoreFailed(own, read.Error); return; }
        bool rebooted = _rebooted.Remove(own.Key);
        if (!Same(m, own.Key, read.Value, own.Written))
        {
            if (rebooted) { Close(own, JournalKind.Dropped, "reset by the reboot"); _restores.Remove(own.Key); return; }
            Close(own, JournalKind.Relinquished, "changed by hand");
            _restores[own.Key] = new ResourceStatus(own.Key, own.TypeId, ActionStatus.Relinquished, "changed by hand: not restored");
            onEvent?.Invoke("mode-drift", $"{own.Key} changed by hand: not restored");
            return;
        }
        var res = await ModuleWriteAsync(m, new ResourceIntent(own.Key, Clone(own.Before)), "restore", own.Before, ct);
        if (!res.Ok) { RestoreFailed(own, res.Error); return; }
        Close(own, JournalKind.Restored, "");
        _restores.Remove(own.Key);
    }

    private void RestoreFailed(OwnedResource own, string error)
    {
        int tries = own.RestoreTries + 1;
        bool final = tries >= MaxRestoreTries;
        journal.Append(new JournalRecord { At = time.GetUtcNow(), Kind = JournalKind.RestoreFailed, ModeId = own.ModeId, TypeId = own.TypeId, Key = own.Key, Final = final, Detail = error });
        string detail = final ? $"{error} - given up after {tries.ToString(CultureInfo.InvariantCulture)} tries" : $"{error} - try {tries.ToString(CultureInfo.InvariantCulture)} of {MaxRestoreTries.ToString(CultureInfo.InvariantCulture)}";
        _restores[own.Key] = new ResourceStatus(own.Key, own.TypeId, ActionStatus.RestoreFailed, detail);
        if (final)
        {
            _owned.Remove(own.Key);
            onEvent?.Invoke("action-failed", $"{own.Key}: restore failed: {detail}");
        }
        else _owned[own.Key] = own with { RestoreTries = tries };
    }

    private void Record(OwnedResource own, JsonNode? written, string modeId)
    {
        var now = time.GetUtcNow();
        journal.Append(new JournalRecord { At = now, Kind = JournalKind.Applied, ModeId = modeId, TypeId = own.TypeId, Key = own.Key, Value = Clone(written) });
        _owned[own.Key] = own with { ModeId = modeId, Written = Clone(written), Applied = true, HadPrior = false, PriorWritten = null, RestoreTries = 0, At = now };
    }

    private void Close(OwnedResource own, JournalKind kind, string detail)
    {
        journal.Append(new JournalRecord { At = time.GetUtcNow(), Kind = kind, ModeId = own.ModeId, TypeId = own.TypeId, Key = own.Key, Detail = detail });
        _owned.Remove(own.Key);
    }

    /// <summary>The one place a module writes the machine: a dry run logs <paramref name="verb"/> instead and remembers the value.</summary>
    private async Task<ApplyResult> ModuleWriteAsync(IActionModule m, ResourceIntent intent, string verb, JsonNode? before, CancellationToken ct)
    {
        if (dryRun is not null)
        {
            dryRun($"dry run, would {verb} {intent.Key} to {Text(intent.Target)}");
            var machine = _dryValues.TryGetValue(intent.Key, out var spared) ? spared.Machine : Clone(before);
            _dryValues[intent.Key] = (Clone(intent.Target), machine);
            return ApplyResult.Written(Clone(intent.Target));
        }
        try { return await m.ApplyAsync(intent, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { return ApplyResult.Failed(e.Message); }
    }

    private Task<ResourceRead> ReadAsync(IActionModule m, string key, CancellationToken ct) =>
        dryRun is null ? ModuleReadAsync(m, key, ct) : DryReadAsync(m, key, ct);

    /// <summary>A dry run's read: the spared write while it holds, else the machine.</summary>
    private async Task<ResourceRead> DryReadAsync(IActionModule m, string key, CancellationToken ct)
    {
        bool known = _dryValues.TryGetValue(key, out var spared);
        if (known && (_owned.ContainsKey(key) || m is IChecksOnTransition)) return ResourceRead.Of(Clone(spared.Value));
        if (m is IChecksOnTransition) return ResourceRead.Of(JsonValue.Create("not read in a dry run"));
        var read = await ModuleReadAsync(m, key, ct);
        if (!known || !read.Ok) return read;
        if (Same(m, key, read.Value, spared.Machine)) return ResourceRead.Of(Clone(spared.Value));
        _dryValues.Remove(key);
        return read;
    }

    private static async Task<ResourceRead> ModuleReadAsync(IActionModule m, string key, CancellationToken ct)
    {
        try { return await m.ReadAsync(key, ct) ?? ResourceRead.Failed("no answer"); }
        catch (Exception e) when (e is not OperationCanceledException) { return ResourceRead.Failed(e.Message); }
    }

    /// <summary>A module that cannot compare says "different": that only ever costs a write or a let-go, never a false claim.</summary>
    private bool Same(IActionModule m, string key, JsonNode? a, JsonNode? b)
    {
        // A dry run reads back targets, and a module need not compare two of them (a target may mean something only
        // beside a real read): a value is itself, whatever the module can say of it.
        if (dryRun is not null && JsonNode.DeepEquals(a, b)) return true;
        try { return m.Equivalent(key, a, b); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            onEvent?.Invoke("action-failed", $"{key}: compare failed: {e.Message}");
            return false;
        }
    }

    private static JsonNode? Clone(JsonNode? n) => n?.DeepClone();

    private static string Text(JsonNode? n) => n?.ToJsonString() ?? "null";
}
