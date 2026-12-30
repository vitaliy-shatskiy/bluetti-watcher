using System.Text.Json;
using BluettiWatcher.Decision;

namespace BluettiWatcher.DtekWatcher;

/// <summary>
/// The outage schedule beside the station loop (design.md §11 DTEK module): reads the dataset and, best effort, the distributor's
/// site on its own cadence, on its own task, never under the decision gate; keeps the schedule in use on disk; finds the
/// house's queue from the real cuts. It informs only. With <c>dtekWatcher.enabled</c> false it makes no source and no
/// request. The host reaches it only through <see cref="DtekWatcherGuard"/>.
/// </summary>
internal sealed class DtekWatcherService(StationConfig config, Func<IDtekSource> makeSource, IDtekStore store, TimeProvider time, Action<string> log,
    DtekSourceSettings? settings = null) : IDtekWatcher
{
    public static readonly TimeSpan DatasetEvery = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan SiteEvery = TimeSpan.FromHours(1);
    public static readonly TimeSpan SiteEveryInCut = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan SiteEveryBlocked = TimeSpan.FromHours(6);
    /// <summary>Challenge answers in a row after which the site is tried only every 6 hours.</summary>
    public const int BlockedBackOff = 24;
    /// <summary>A cut's end is known only when the readings around it are at most this far apart.</summary>
    public static readonly TimeSpan EdgeBlind = TimeSpan.FromMinutes(5);
    /// <summary>A collection time further ahead of the clock than this is taken as now.</summary>
    public static readonly TimeSpan ClockSlack = TimeSpan.FromMinutes(10);
    /// <summary>One changed event per queue and day in this time; one failed/ok pair per source in an hour.</summary>
    public static readonly TimeSpan ChangedEvery = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan StreakEvery = TimeSpan.FromHours(1);
    private static readonly TimeSpan Wake = TimeSpan.FromSeconds(60);
    /// <summary>Forced reads (the page's refresh) come at least this long after the last dataset read (design.md §11 rule 31).</summary>
    public static readonly TimeSpan ForcedEvery = TimeSpan.FromSeconds(30);
    private const string MetaKey = "dtekWatcher";
    private const string LateKey = "dtekWatcherLateness";
    private const string HistoryKey = "dtekWatcherHistory";

    private readonly Lock _lock = new();
    private readonly TimeZoneInfo _tz = DtekTime.Kyiv;
    private readonly Dictionary<string, DateTimeOffset> _changedAt = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTimeOffset FailedAt, bool OwesOk)> _streaks = new(StringComparer.Ordinal);
    private readonly DtekSourceSettings _settings = settings ?? new DtekSourceSettings(config, log);
    private readonly DtekSnapshot _snap = Load(config.DtekWatcher, store, log, time);
    private IDtekSource? _source;
    /// <summary>The source generation the state and the source were last brought to; -1 = not yet.</summary>
    private long _generation = -1;
    private bool _cut;
    private bool _forced;
    /// <summary>Why the last dataset read could not tell its collector's check; "" = it could. Logged when it changes.</summary>
    private string _checkProblem = "";
    private bool _unsaved;
    private bool _lateUnsaved;
    private bool _historyUnsaved;
    private DateTimeOffset? _lastOnAt;
    private DateTimeOffset? _lastOffAt;

    /// <summary>The effective section: the page's dataset URL in force, or config.json's (design.md §11 rule 30).</summary>
    private DtekConfig Cfg => _settings.Effective;

    public bool Enabled => Cfg is { Enabled: true } c && c.Problem() is null;

    public void Dispose() => _source?.Dispose();

    /// <summary>
    /// The saved state; anything wrong with the row (unreadable store, damaged or wrong-typed JSON) starts fresh. What was
    /// counted against another <c>dtekWatcher.group</c> than the one set now is dropped: an edited value is a fresh hint.
    /// A schedule saved before its source URL was kept is taken as read from config.json's URL.
    /// </summary>
    private static DtekSnapshot Load(DtekConfig cfg, IDtekStore store, Action<string> log, TimeProvider time)
    {
        try
        {
            var snap = store.GetMeta(MetaKey) is { } json ? DtekSnapshot.Normalize(JsonSerializer.Deserialize(json, StationJson.Default.DtekSnapshot)) : new DtekSnapshot();
            snap.Hint = DtekHint.For(snap.Hint, DtekOutlook.Manual(cfg));
            snap.Late = LoadLate(store, log, cfg.MinCut);
            snap.History = SourcedHistory(snap, store, log, time);
            if (snap.Schedule is not null) snap.SourceUrl ??= cfg.DatasetUrl;
            return snap;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log($"dtek watcher: saved state unreadable, starting fresh: {e.GetType().Name}");
            var snap = new DtekSnapshot { Late = LoadLate(store, log, cfg.MinCut) };
            snap.History = SourcedHistory(snap, store, log, time);
            return snap;
        }
    }

    /// <summary>
    /// The saved history when the state says which source it was read from; a state without one (fresh, unreadable, or from
    /// before the history existed) cannot vouch for it, so a non-empty one is dropped: it may be another region's (rule 30).
    /// </summary>
    private static List<DtekDay> SourcedHistory(DtekSnapshot snap, IDtekStore store, Action<string> log, TimeProvider time)
    {
        var history = LoadHistory(store, log, time.GetUtcNow());
        if (snap.SourceUrl is not null || history.Count == 0) return history;
        log($"dtek watcher: the saved state names no source, its {history.Count} history days are dropped");
        return [];
    }

    /// <summary>
    /// The 30-day history, on its own key, entry by entry: a wrong-typed or out-of-bounds entry is dropped alone; a damaged
    /// or unreadable list is an empty one, the rest of the state kept (design.md §11 rule 12).
    /// </summary>
    private static List<DtekDay> LoadHistory(IDtekStore store, Action<string> log, DateTimeOffset now)
    {
        try
        {
            if (store.GetMeta(HistoryKey) is not { } json) return [];
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) { log("dtek watcher: saved history is no list, starting it empty"); return []; }
            var days = new List<DtekDay?>();
            int bad = 0;
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                try { days.Add(e.Deserialize(StationJson.Default.DtekDay)); }
                catch (JsonException) { bad++; }
            }
            var kept = DtekTime.History(days, now, DtekTime.Kyiv);
            if (kept.Count < days.Count + bad) log($"dtek watcher: {days.Count + bad - kept.Count} saved history entries dropped (wrong type, out of bounds or older than {DtekTime.HistoryDays} days)");
            return kept;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log($"dtek watcher: saved history unreadable, starting it empty: {e.GetType().Name}");
            return [];
        }
    }

    /// <summary>
    /// Brings the state to the source in force (design.md §11 rule 30): a new generation rebuilds the source for its host on
    /// the next read; a URL other than the one the state was read from drops the schedule in use, the history, the validator
    /// and the dataset's read state (another source may be another region). Queues, group, site, address and the queue
    /// search stay. Called under the lock.
    /// </summary>
    private void Sync()
    {
        long generation = _settings.Generation;
        if (generation == _generation) return;
        _generation = generation;
        _source?.Dispose();
        _source = null;
        string url = _settings.EffectiveUrl;
        if (string.Equals(_snap.SourceUrl, url, StringComparison.Ordinal)) return;
        bool held = _snap.SourceUrl is not null;
        _snap.SourceUrl = url;
        if (!held) return;
        log($"dtek watcher: the dataset URL is now {url}: the schedule, its history and the validator are dropped");
        _snap.Schedule = null;
        _snap.History = [];
        _snap.DatasetETag = null;
        _snap.DatasetTriedAt = null;
        _snap.DatasetCheckedAt = null;
        (_snap.Emergency, _snap.EmergencyAt) = (null, null);
        _snap.DatasetError = "";
        _snap.DatasetDetail = "";
        _historyUnsaved = true;
        Save();
    }

    /// <summary>
    /// The lateness list, on its own key: damaged, wrong-typed or unreadable is an empty list, the rest of the state kept. An entry
    /// of a cut shorter than <paramref name="minCut"/> (saved before the minimum existed, or under a smaller one) is dropped.
    /// </summary>
    private static List<DtekLate> LoadLate(IDtekStore store, Action<string> log, TimeSpan minCut)
    {
        try
        {
            return store.GetMeta(LateKey) is { } json ? [.. DtekLate.Sound(JsonSerializer.Deserialize(json, StationJson.Default.ListDtekLate)).Where(e => e.End - e.Start >= minCut)] : [];
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log($"dtek watcher: saved lateness unreadable, starting it empty: {e.GetType().Name}");
            return [];
        }
    }

    /// <summary>The state to disk. A store that fails (a locked database) keeps the state in memory; the next change or look saves it.</summary>
    private void Save()
    {
        try
        {
            // The open cut is cleared before its lateness is written: a crash between the two loses the entry, never doubles it.
            store.SetMeta(MetaKey, JsonSerializer.Serialize(_snap, StationJson.Default.DtekSnapshot));
            if (_lateUnsaved)
            {
                store.SetMeta(LateKey, JsonSerializer.Serialize(_snap.Late, StationJson.Default.ListDtekLate));
                _lateUnsaved = false;
            }
            if (_historyUnsaved)
            {
                store.SetMeta(HistoryKey, JsonSerializer.Serialize(_snap.History, StationJson.Default.ListDtekDay));
                _historyUnsaved = false;
            }
            _unsaved = false;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            if (!_unsaved) log($"dtek watcher: state not saved, kept in memory: {e.GetType().Name}: {e.Message}");
            _unsaved = true;
        }
    }

    /// <summary>An event for the page's list; a store that fails loses the event, never the module.</summary>
    private void Tell(DateTimeOffset now, string kind, string detail)
    {
        try { store.AddEvent(now, kind, detail); }
        catch (Exception e) when (e is not OperationCanceledException) { log($"dtek watcher: event {kind} not stored: {e.GetType().Name}"); }
    }

    private static bool Due(DateTimeOffset? last, DateTimeOffset now, TimeSpan every) => last is not { } at || now - at >= every || now < at;

    /// <summary>
    /// The loop: one look a minute, a read only when one is due; a saved URL or a refresh wakes it at once. Ends with the
    /// token; returns at once when off, and when the module turns off (the guard waits for the next change then).
    /// </summary>
    public async Task RunAsync(CancellationToken ct)
    {
        if (!Cfg.Enabled) return;
        if (Cfg.Problem() is { } problem) { log($"dtek watcher: off - {problem}"); return; }
        try
        {
            while (!ct.IsCancellationRequested && Enabled)
            {
                var woken = _settings.NextWake;   // taken before the look: a wake during it is not lost
                try { await TickAsync(ct); }
                catch (Exception e) when (e is not OperationCanceledException) { log($"dtek watcher: read failed: {e.GetType().Name}: {e.Message}"); }
                using var nap = CancellationTokenSource.CreateLinkedTokenSource(ct);
                await Task.WhenAny(Task.Delay(Wake, time, nap.Token), woken);
                await nap.CancelAsync();
                ct.ThrowIfCancellationRequested();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // stopping with the service
        }
    }

    /// <summary>
    /// One look: the dataset when 30 minutes passed; the site when its hour passed (15 minutes in a cut, 6 hours after 24
    /// challenge answers in a row). Every outcome of a read, an exception nobody expected included, records the attempt,
    /// so a failed read comes again on the same cadence, never sooner. true = a read ran.
    /// </summary>
    public async Task<bool> TickAsync(CancellationToken ct)
    {
        if (!Enabled) return false;
        var now = time.GetUtcNow();
        bool dataset, site;
        string? etag;
        long generation;
        IDtekSource? source;
        string unbuilt = "";
        lock (_lock)
        {
            if (!Reads(now, out dataset, out site, out etag)) return false;
            generation = _generation;
            source = Built(out unbuilt);
        }
        if (dataset)
        {
            var answer = await ReadDatasetAsync(source, unbuilt, etag, ct);
            lock (_lock) if (Current(generation, "dataset")) Apply(answer, time.GetUtcNow());
        }
        if (site)
        {
            var answer = await ReadSiteAsync(source, unbuilt, ct);
            lock (_lock) if (Current(generation, "site")) Apply(answer, time.GetUtcNow());
        }
        return true;
    }

    /// <summary>Which reads are due now, and the dataset's validator; false = none. Called under the lock.</summary>
    private bool Reads(DateTimeOffset now, out bool dataset, out bool site, out string? etag)
    {
        Sync();
        if (_unsaved) Save();
        dataset = Due(_snap.DatasetTriedAt, now, DatasetEvery) || (_forced && Due(_snap.DatasetTriedAt, now, ForcedEvery));
        if (dataset) _forced = false;
        site = Cfg.Site && Due(_snap.SiteTriedAt, now, SiteCadence());
        // The validator stands only for a schedule still held and an announcement once read: without them the whole answer is asked for.
        etag = _snap.Schedule is null || _snap.EmergencyAt is null ? null : _snap.DatasetETag;
        return dataset || site;
    }

    /// <summary>The site's cadence: 6 hours after 24 challenge answers in a row, else 15 minutes in a cut, else an hour.</summary>
    private TimeSpan SiteCadence()
    {
        if (_snap.SiteBlocked >= BlockedBackOff) return SiteEveryBlocked;
        return _cut ? SiteEveryInCut : SiteEvery;
    }

    /// <summary>The source in force; null with the reason when it cannot be built. Called under the lock.</summary>
    private IDtekSource? Built(out string unbuilt)
    {
        unbuilt = "";
        // Built under the lock for the source in force: a URL saved later rebuilds it (Sync).
        try { return _source ??= makeSource(); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            unbuilt = Unexpected(e);
            return null;
        }
    }

    private static async Task<DtekDatasetResult> ReadDatasetAsync(IDtekSource? source, string unbuilt, string? etag, CancellationToken ct)
    {
        try { return source is null ? new(DtekStatus.Refused, null, null, false, unbuilt) : await source.DatasetAsync(etag, ct); }
        catch (Exception e) when (!ct.IsCancellationRequested) { return new(DtekStatus.Refused, null, null, false, Unexpected(e)); }
    }

    private async Task<DtekFetch> ReadSiteAsync(IDtekSource? source, string unbuilt, CancellationToken ct)
    {
        try { return source is null ? new(new(DtekStatus.Refused, null, null, unbuilt), null) : await source.SiteAsync(Cfg.HasAddress, ct); }
        catch (Exception e) when (!ct.IsCancellationRequested) { return new(new(DtekStatus.Refused, null, null, Unexpected(e)), null); }
    }

    /// <summary>An answer of a read started before the source changed is dropped whole and records no attempt (design.md §11 rule 30).</summary>
    private bool Current(long generation, string what)
    {
        if (generation == _settings.Generation) return true;
        log($"dtek watcher: a {what} answer read before the source changed is dropped");
        return false;
    }

    private static string Unexpected(Exception e) => DtekParser.Clean($"{e.GetType().Name}: {e.Message}", DtekSnapshot.MaxDetail);

    private static string Class(DtekStatus s) => s switch
    {
        DtekStatus.Network => "network",
        DtekStatus.Blocked => "blocked",
        DtekStatus.Format => "format",
        DtekStatus.Refused => "failed",
        DtekStatus.Stale => "stale",
        _ => "",
    };

    /// <summary>One event per failure streak of a source and one on its recovery; at most one such pair per source in an hour.</summary>
    private void Streak(string source, string before, string after, string detail, DateTimeOffset now)
    {
        _streaks.TryGetValue(source, out var last);
        if (after.Length > 0 && before.Length == 0)
        {
            log($"dtek watcher: {source} read failed ({after}): {detail}");
            if (last.FailedAt != default && !Due(last.FailedAt, now, StreakEvery)) return;
            _streaks[source] = (now, true);
            Tell(now, "dtek-watcher-failed", $"{source}: {after}: {detail}");
        }
        // A running failure that changes class (format to stale) is the same streak: logged, never a second event.
        else if (after.Length > 0 && !string.Equals(before, after, StringComparison.Ordinal)) log($"dtek watcher: {source} still fails, now ({after}): {detail}");
        else if (after.Length == 0 && before.Length > 0)
        {
            log($"dtek watcher: {source} is read again");
            if (!last.OwesOk && last.FailedAt != default) return;
            _streaks[source] = (last.FailedAt, false);
            Tell(now, "dtek-watcher-ok", $"{source}: read again");
        }
    }

    private static bool SameCells(DtekSchedule a, DtekSchedule b) =>
        a.Days.Count == b.Days.Count && a.Days.Zip(b.Days).All(p => p.First.Start == p.Second.Start && p.First.Queues.Count == p.Second.Queues.Count
            && p.First.Queues.All(q => p.Second.Queues.TryGetValue(q.Key, out var cells) && string.Equals(cells, q.Value, StringComparison.Ordinal)));

    /// <summary>
    /// The schedule in use is the one with the newest update time of the distributor among what the sources returned. The
    /// same update collected again only moves the collection time. A candidate whose update time cannot be read, against
    /// a held one that can, is taken only when its content differs and it was collected later (the view's note says so).
    /// A change of a shown queue's planned windows is an event, at most one per queue and day in 10 minutes.
    /// </summary>
    private void TakeIn(DtekSchedule candidate, DateTimeOffset now)
    {
        var current = _snap.Schedule;
        if (current is not null && !Supersedes(current, candidate)) return;
        var all = DtekOutlook.Moved(current, candidate, DtekOutlook.Shown(Cfg, _snap), _tz);
        var moved = all.Where(m => Due(_changedAt.GetValueOrDefault(m.Key, DateTimeOffset.MinValue), now, ChangedEvery)).ToList();
        // Another schedule: neither the dataset's validator nor its check speaks of it, until the dataset itself answers with it.
        if (current is null || !SameCells(current, candidate)) (_snap.DatasetETag, _snap.DatasetCheckedAt) = (null, null);
        _snap.Schedule = candidate;
        Remember(candidate, now);
        // Every moved plan during a cut counts, the ones the event's 10 minutes hold back too.
        if (all.Count > 0 && _snap.OpenCut is { PlanChanges: < DtekOpenCut.MaxPlanChanges } open) open.PlanChanges++;
        if (moved.Count == 0) return;
        if (_changedAt.Count > 256) _changedAt.Clear();
        foreach (var m in moved) _changedAt[m.Key] = now;
        string text = string.Join("; ", moved.Select(m => m.Text));
        Tell(now, "dtek-watcher-changed", text);
        log($"dtek watcher: the plan moved: {text}");
    }

    /// <summary>
    /// Whether <paramref name="candidate"/> replaces the schedule in use (the rules of <see cref="TakeIn"/>). The same update
    /// collected again is not taken in; it moves the held one's collection time and source when it was collected later.
    /// </summary>
    private static bool Supersedes(DtekSchedule current, DtekSchedule candidate)
    {
        if (candidate.UpdateAt is null && current.UpdateAt is not null)
            return !(candidate.CollectedAt <= current.CollectedAt || SameCells(current, candidate));
        var mine = current.UpdateAt ?? DateTimeOffset.MinValue;
        var theirs = candidate.UpdateAt ?? DateTimeOffset.MinValue;
        if (theirs < mine) return false;
        if (theirs == mine && string.Equals(current.Update, candidate.Update, StringComparison.Ordinal) && SameCells(current, candidate))
        {
            if (candidate.CollectedAt > current.CollectedAt) { current.CollectedAt = candidate.CollectedAt; current.Source = candidate.Source; }
            return false;
        }
        return !(theirs == mine && candidate.CollectedAt <= current.CollectedAt);   // nothing newer by either time
    }

    /// <summary>The history after a schedule is taken in: its days replace the saved ones of their Kyiv dates; days older than 30 go (design.md §11 rule 12).</summary>
    private void Remember(DtekSchedule taken, DateTimeOffset now)
    {
        _snap.History = DtekTime.History([.. _snap.History, .. taken.Days], now, _tz);
        _historyUnsaved = true;
    }

    /// <summary>
    /// A schedule a source returned, bounded against the clock; null with the reason when it cannot be used: stale when only
    /// its days are past (the source stopped updating), else format.
    /// </summary>
    private DtekSchedule? Accept(DtekSchedule schedule, DateTimeOffset now, out DtekStatus status, out string problem)
    {
        if (schedule.CollectedAt > now + ClockSlack) schedule.CollectedAt = now;   // a source's clock ahead of ours never makes a schedule fresh for long
        (status, problem) = DtekTime.Problem(schedule, now, _tz) ?? (DtekStatus.Ok, "");
        return status == DtekStatus.Ok ? schedule : null;
    }

    /// <summary>The announcement of the newest answer stands, whatever became of its schedule; an older one (a lagging mirror) says nothing.</summary>
    private void Announce(bool? emergency, DateTimeOffset collected, DateTimeOffset now)
    {
        var at = collected < now ? collected : now;   // a source's clock ahead of ours never hides the next answer
        if (at < _snap.EmergencyAt) return;
        bool? held = _snap.EmergencyAt is null ? false : _snap.Emergency;
        if (emergency != held)
        {
            log(emergency switch
            {
                true => "dtek watcher: emergency outages are announced: the schedules are not in force",
                false => "dtek watcher: emergency outages are no longer announced",
                null => "dtek watcher: the source cannot tell whether the schedules are in force",
            });
        }
        (_snap.Emergency, _snap.EmergencyAt) = (emergency, at);
    }

    private void Apply(DtekDatasetResult answer, DateTimeOffset now)
    {
        string before = _snap.DatasetError;
        _snap.DatasetTriedAt = now;
        var status = answer.Status;
        string detail = answer.Detail;
        bool holds = answer is { Status: DtekStatus.Ok, NotModified: true };   // the dataset still holds the schedule in use
        if (answer is { Status: DtekStatus.Ok, NotModified: false, Schedule: { } schedule })
        {
            if (string.Equals(schedule.Source, "endpoint", StringComparison.Ordinal)) schedule.CollectedAt = now;   // format B carries no collection time: the read is it
            Announce(answer.Emergency, schedule.CollectedAt, now);
            if (Accept(schedule, now, out var refused, out string problem) is { } sound)
            {
                TakeIn(sound, now);
                holds = _snap.Schedule is { } held && SameCells(held, sound);
                _snap.DatasetETag = holds && DtekParser.Clean(answer.ETag, 200) is { Length: > 0 } tag ? tag : null;   // only for the schedule in use: a 304 confirms it
            }
            else (status, detail) = (refused, problem);
        }
        else if (answer.AnnouncedAt is { } announced) Announce(answer.Emergency, announced, now);
        // Not modified: collected by the dataset no later than before, so the collection time stays the dataset's own; its
        // collector's check is what says the schedule still stands. A check ahead of the clock says nothing.
        if (holds && answer.CheckedAt is { } at && at <= now + ClockSlack) _snap.DatasetCheckedAt = at;
        if (answer.Status == DtekStatus.Ok) SayCheck(DtekParser.Clean(answer.CheckProblem, DtekSnapshot.MaxDetail));
        _snap.DatasetError = Class(status);
        _snap.DatasetDetail = status == DtekStatus.Ok ? "" : DtekParser.Clean(detail, DtekSnapshot.MaxDetail);
        Streak("dataset", before, _snap.DatasetError, _snap.DatasetDetail, now);
        Save();
    }

    /// <summary>A check that cannot be read makes an unchanged schedule stale in time: the log says why, once per reason.</summary>
    private void SayCheck(string problem)
    {
        if (string.Equals(problem, _checkProblem, StringComparison.Ordinal)) return;
        _checkProblem = problem;
        log(problem.Length > 0 ? $"dtek watcher: the dataset's last check is not known: {problem}" : "dtek watcher: the dataset's last check is known again");
    }

    private void Apply(DtekFetch answer, DateTimeOffset now)
    {
        string before = _snap.SiteError;
        _snap.SiteTriedAt = now;
        _snap.SiteBlocked = answer.Page.Status == DtekStatus.Blocked ? _snap.SiteBlocked + 1 : 0;
        string error = Class(answer.Page.Status), detail = answer.Page.Detail;
        if (answer.Page is { Status: DtekStatus.Ok, Schedule: { } schedule })
        {
            schedule.CollectedAt = now;
            if (Accept(schedule, now, out var refused, out string problem) is { } sound)
            {
                TakeIn(sound, now);
                if (answer.House is { Status: DtekStatus.Ok, House: { } house })
                {
                    house.FetchedAt = now;
                    _snap.House = house;
                    _snap.Match = DtekMatcher.Keep(_snap.Match, DtekOutlook.HouseQueues(Cfg, _snap).Queues);
                }
                else if (answer.House is { } failed) (error, detail) = (Class(failed.Status), failed.Detail);
            }
            else (error, detail) = (Class(refused), problem);
        }
        _snap.SiteError = error;
        _snap.SiteDetail = error.Length > 0 ? DtekParser.Clean(detail, DtekSnapshot.MaxDetail) : "";
        Streak("site", before, error, _snap.SiteDetail, now);
        Save();
    }

    /// <summary>The house's queues of a schedule, alone: what a cut that begins now will be compared with. A set keeps its members.</summary>
    private static DtekSchedule? Held(DtekSchedule? s, IReadOnlyList<string> queues)
    {
        if (s is null || queues.Count == 0) return null;
        var keep = queues.SelectMany(DtekTime.Members).ToHashSet(StringComparer.Ordinal);
        return new DtekSchedule
        {
            Update = s.Update, UpdateAt = s.UpdateAt, CollectedAt = s.CollectedAt, Source = s.Source,
            Days = [.. s.Days.Select(d => new DtekDay { Start = d.Start, Queues = d.Queues.Where(q => keep.Contains(q.Key)).ToDictionary(q => q.Key, q => q.Value, StringComparer.Ordinal) })],
        };
    }

    /// <summary>
    /// After a poll: follows the cut the decision recorded, and when mains is confirmed back hands the finished cut to the
    /// matcher, against the schedule held when the cut began. A plan that changed during the cut tells nothing: such a
    /// cut neither counts nor contradicts. Reads the state, changes nothing in it.
    /// </summary>
    public void AfterPoll(StationState state)
    {
        if (!Enabled || state is not { } s) return;
        lock (_lock)
        {
            Sync();
            NoteEdges(s);
            _cut = s.Cut;
            var queues = DtekOutlook.HouseQueues(Cfg, _snap).Queues;
            var compared = DtekOutlook.Compared(Cfg, _snap);
            if (s.Cut && _snap.OpenCut is null) StartCut(s, compared);
            else if (_snap.OpenCut is { } open && !s.Cut && !s.CutBeforeGap) EndCut(open, s, queues, compared);
        }
    }

    /// <summary>The last reading's time as the latest seen with mains on, or off. Called under the lock.</summary>
    private void NoteEdges(StationState s)
    {
        if (s.LastAt is not { } at) return;
        if (s.OnSince is not null) _lastOnAt = at;
        if (s.OffSince is not null) _lastOffAt = at;
    }

    /// <summary>A cut the decision recorded begins: its start, whether that start is known, the schedule held for it. Called under the lock.</summary>
    private void StartCut(StationState s, IReadOnlyList<string> compared)
    {
        var start = s.OffSince ?? s.CutSince ?? time.GetUtcNow();
        bool known = _lastOnAt is { } on && start >= on && start - on <= EdgeBlind;
        _snap.OpenCut = new DtekOpenCut { Start = start, StartKnown = known, Held = Held(_snap.Schedule, compared) };
        Save();
    }

    /// <summary>Mains is confirmed back: the finished cut's lateness and queue match, when both its edges are known. Called under the lock.</summary>
    private void EndCut(DtekOpenCut open, StationState s, IReadOnlyList<string> queues, IReadOnlyList<string> compared)
    {
        // A cut whose end fell in a gap of readings (a hibernated PC) has no known end.
        bool edges = open.StartKnown && s.MainsBackAt is { } back0 && back0 > open.Start && _lastOffAt is { } off && back0 >= off && back0 - off <= EdgeBlind;
        if (edges) RecordLateness(open, s);
        if (edges && open.Held is { } held && _snap.Schedule is { } current && DtekOutlook.SameWindows(held, current, compared, _tz))
            MatchCut(new DtekCut(open.Start, s.MainsBackAt!.Value), held, queues);
        _snap.OpenCut = null;
        Save();
    }

    /// <summary>
    /// Lateness: against the plan as it stands now, edits during the cut included (design.md §11 rule 25).
    /// Only with one queue in play (fixed, manual or the only one): several shown queues say nothing of one's lateness.
    /// A manual set of queues is one in play: the house loses power for their union, recorded as such (Union).
    /// </summary>
    private void RecordLateness(DtekOpenCut open, StationState s)
    {
        if (DtekOutlook.Shown(Cfg, _snap) is [_] one && DtekOutlook.Lateness(new DtekCut(open.Start, s.MainsBackAt!.Value), _snap.Schedule, open.Held, one, _tz, Cfg.MinCut) is { } late
            && !_snap.Late.Exists(e => e.Start == late.Start))
        {
            _snap.Late.Add(late);
            if (_snap.Late.Count > DtekLate.Kept) _snap.Late.RemoveRange(0, _snap.Late.Count - DtekLate.Kept);
            _lateUnsaved = true;
        }
    }

    /// <summary>The finished cut handed to the queue search and, with a manual queue, to its hint.</summary>
    private void MatchCut(DtekCut seen, DtekSchedule held, IReadOnlyList<string> queues)
    {
        var match = DtekMatcher.Apply(_snap.Match, seen, held, queues, _tz, Cfg.MinCut);
        if (!ReferenceEquals(match, _snap.Match))
        {
            if (!string.Equals(match.Fixed, _snap.Match.Fixed, StringComparison.Ordinal)) log($"dtek watcher: queue {(match.Fixed is { } f ? $"fixed: {f}" : $"open again (was {_snap.Match.Fixed})")}");
            _snap.Match = match;
        }
        if (DtekOutlook.Manual(Cfg) is { } manual) Hint(manual, seen, held, queues);
    }

    /// <summary>
    /// The manual queue against a finished cut (design.md §11 rule 20). Two cuts in a row for one other queue refute it: one event,
    /// and the queue followed from then on is the detected one, as if the search had fixed it.
    /// </summary>
    private void Hint(string manual, DtekCut seen, DtekSchedule held, IReadOnlyList<string> queues)
    {
        bool stood = DtekOutlook.RefutedBy(Cfg, _snap) is null;
        _snap.Hint = DtekMatcher.Hint(_snap.Hint, manual, seen, held, queues, _tz, Cfg.MinCut);
        if (!stood || _snap.Hint.RefutedBy is not { } by) return;
        _snap.Match = new DtekMatch { Fixed = by, Candidate = by, Count = DtekMatcher.Needed };
        Tell(time.GetUtcNow(), "dtek-watcher-queue-changed", $"{manual} -> {by}: two cuts in a row followed {by}, not dtekWatcher.group {manual}");
        log($"dtek watcher: dtekWatcher.group {manual} refuted by two cuts in a row: {by} is followed");
    }

    /// <summary>What the page and /api/now show now.</summary>
    public DtekView View(bool cut, double? hoursLeft, double? hoursToHibernate = null) => View(cut, hoursLeft, hoursToHibernate, null);

    /// <summary>The same with the last reading's state of charge, for <c>socAtReturn</c>.</summary>
    public DtekView View(bool cut, double? hoursLeft, double? hoursToHibernate, double? soc)
    {
        lock (_lock)
        {
            if (Enabled) Sync();
            return DtekOutlook.Compute(Cfg, _snap, cut, hoursLeft, time, _tz, hoursToHibernate, soc);
        }
    }

    /// <summary>GET /api/settings/outage-schedule.</summary>
    public DtekSourceView SourceView()
    {
        lock (_lock)
        {
            bool on = Enabled;
            if (on) Sync();
            return new DtekSourceView(_settings.Url ?? "", _settings.EffectiveUrl, on, _snap.DatasetTriedAt, _snap.DatasetError);
        }
    }

    public PageNote? SetSource(string url) => _settings.Set(url);

    /// <summary>A dataset read on the next loop pass, woken at once; forced reads stay 30 s apart, asks between them are one (design.md §11 rule 31).</summary>
    public void Refresh()
    {
        lock (_lock) _forced = true;
        _settings.Wake();
    }

    /// <summary>The queue search as saved, for tests.</summary>
    internal DtekMatch Match { get { lock (_lock) return _snap.Match; } }

    /// <summary>Challenge answers of the site in a row, for tests.</summary>
    internal int SiteBlocked { get { lock (_lock) return _snap.SiteBlocked; } }

    /// <summary>The dataset's validator as held, for tests.</summary>
    internal string? DatasetETag { get { lock (_lock) return _snap.DatasetETag; } }
}
