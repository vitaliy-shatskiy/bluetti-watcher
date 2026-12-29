using System.Globalization;
using BluettiWatcher.Decision;
using BluettiWatcher.Runtime;
using BluettiWatcher.Storage;

namespace BluettiWatcher.Http;

internal sealed partial class StationApi
{
    /// <summary>Hours of battery at the current load by the efficiency formula alone (capacity x efficiency); null on mains or with no load.</summary>
    internal static double? HoursLeft(Reading? r, StationConfig c) => RuntimeEstimator.Estimate(r, [], 0, c, null).HoursLeft;

    /// <summary>Hours down to <c>hibernateAt</c>, when the PC hibernates, by the efficiency formula alone; null on mains or with no load.</summary>
    internal static double? HoursToHibernate(Reading? r, StationConfig c) => RuntimeEstimator.Estimate(r, [], 0, c, null).HoursToHibernate;

    /// <summary>The meta key of the learned efficiency, "value;unix seconds of the last update" (design.md §7 Battery time).</summary>
    internal const string LearnedKey = "runtimeEfficiency";
    /// <summary>The meta key of the battery capacity (Wh, empty when unknown) the cached runtime data belongs to.</summary>
    internal const string RuntimeCapacityKey = "runtimeCapacityWh";
    /// <summary>The weight a new clean window gets against the learned value; at most one update per rate window.</summary>
    internal const double LearnWeight = 0.25;
    private readonly Lock _capSyncGate = new();
    private bool _capSyncDone;
    private long _capSyncGeneration;
    private readonly Lock _learnGate = new();
    private double? _learned;
    private long _learnedAt;
    private bool _learnedRead;
    /// <summary>The runtime generation the learned value was read under: a station or capacity change (which clears it) reads it again.</summary>
    private long _learnedGeneration;
    private readonly HashSet<string> _logged = new(StringComparer.Ordinal);

    internal static string FormatCapacity(int? wh) => wh is { } v ? v.ToString(CultureInfo.InvariantCulture) : "";

    /// <summary>Clears cached learned efficiency and fitted model, and stamps <see cref="RuntimeCapacityKey"/>.</summary>
    internal static void ClearRuntimeMeta(StationStore? store, int? effectiveCapacityWh)
    {
        if (store is null) return;
        store.SetMeta(LearnedKey, "");
        store.SetMeta(ModelKey, "");
        store.SetMeta(RuntimeCapacityKey, FormatCapacity(effectiveCapacityWh));
    }

    /// <summary>
    /// Ensures cached runtime meta matches <see cref="StationConfig.EffectiveCapacityWh"/> across restarts, upgrades and
    /// station/capacity changes. Data without a stamp comes from 2.0.10 or older: learned with config.json's capacityWh, or
    /// with 2304 Wh when it had none.
    /// </summary>
    private bool SyncRuntimeCapacity()
    {
        lock (_capSyncGate)
        {
            long generation = config.RuntimeGeneration;
            if (_capSyncDone && _capSyncGeneration == generation) return true;
            try
            {
                string? stamp = store.GetMeta(RuntimeCapacityKey);
                int? effective = config.EffectiveCapacityWh;
                string current = FormatCapacity(effective);
                if (!string.Equals(stamp ?? FormatCapacity(config.CapacityWhSet ? config.CapacityWh : 2304), current, StringComparison.Ordinal)) ClearRuntimeCache(effective);
                else if (stamp is null) store.SetMeta(RuntimeCapacityKey, current);
                _capSyncGeneration = generation;
                _capSyncDone = true;
                return true;
            }
            catch (Exception e) when (e is System.Data.Common.DbException or InvalidOperationException)
            {
                Once("capacity sync", e);
                _capSyncDone = false;
                return false;
            }
        }
    }

    /// <summary>The stored and the kept values go together under both gates: a writer that passed its generation check has written before the clear, a later one sees the new generation.</summary>
    private void ClearRuntimeCache(int? effectiveCapacityWh)
    {
        lock (_learnGate)
        lock (_modelGate)
        {
            ClearRuntimeMeta(store, effectiveCapacityWh);
            (_learned, _learnedAt, _learnedRead) = (null, 0, false);
            (_model, _modelRead, _modelTriedAt) = (null, false, long.MinValue);
        }
    }

    /// <summary>A failure on the store while answering a GET: logged once per kind, the answer goes on without it.</summary>
    private void Once(string kind, Exception e)
    {
        lock (_logged) if (!_logged.Add(kind)) return;
        log?.Invoke($"battery time: {kind} failed - {e.GetType().Name}: {e.Message}");
    }

    /// <summary>The learned efficiency as stored; a missing, unreadable or out-of-bounds value is none. A failed read is tried again next time.</summary>
    private double? Learned()
    {
        if (!SyncRuntimeCapacity()) return null;
        if (config.EffectiveCapacityWh is null) return null;
        lock (_learnGate)
        {
            long generation = config.RuntimeGeneration;
            if (_learnedRead && _learnedGeneration == generation) return _learned;
            string? raw;
            try { raw = store.GetMeta(LearnedKey); }
            catch (Exception e) when (e is System.Data.Common.DbException or InvalidOperationException) { Once("meta read", e); return null; }
            _learnedRead = true;
            _learnedGeneration = generation;
            var parts = (raw ?? "").Split(';');
            _learned = double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? RuntimeEstimator.Sound(v, config) : null;
            _learnedAt = _learned is not null && parts.Length > 1 && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long at) ? at : 0;
            return _learned;
        }
    }

    /// <summary>The meta key of the fitted battery model (<see cref="FittedRuntime.Format"/>).</summary>
    internal const string ModelKey = "runtimeModel";
    /// <summary>The model is refitted at most this often, seconds: never on each request.</summary>
    internal const long RefitSec = 15 * 60;
    /// <summary>
    /// The newest rows a refit reads: about 14 days at one reading a minute (more with 5-minute aggregates), enough cuts to
    /// fit and to read a range from, and a bounded read every <see cref="RefitSec"/>.
    /// </summary>
    internal const int RefitRows = 20_000;
    private readonly Lock _modelGate = new();
    private FittedRuntime? _model;
    private bool _modelRead;
    private long _modelTriedAt = long.MinValue;
    private long _modelGeneration;

    /// <summary>
    /// The fitted model: read from meta once, refitted from the stored history when it is missing or older than
    /// <see cref="RefitSec"/> (a clock step back refits too), at most one attempt per <see cref="RefitSec"/>. Null when
    /// <c>fittedRuntime</c> is off or nothing could be read or fitted.
    /// </summary>
    private FittedRuntime? Model(long nowSec)
    {
        if (!SyncRuntimeCapacity()) return null;
        if (!config.FittedRuntime || config.EffectiveCapacityWh is null) return null;
        lock (_modelGate)
        {
            long generation = config.RuntimeGeneration;
            if (_modelGeneration != generation)
            {
                _modelRead = false;
                _modelTriedAt = long.MinValue;
                _modelGeneration = generation;
            }
            if (!_modelRead)
            {
                try { _model = FittedRuntime.Parse(store.GetMeta(ModelKey), config); }
                catch (Exception e) when (e is System.Data.Common.DbException or InvalidOperationException) { Once("model read", e); return null; }
                _modelRead = true;
            }
            bool stale = _model is null || nowSec - _model.FittedAt >= RefitSec || nowSec < _model.FittedAt;
            if (stale && (_modelTriedAt == long.MinValue || nowSec - _modelTriedAt >= RefitSec || nowSec < _modelTriedAt))
            {
                _modelTriedAt = nowSec;
                try
                {
                    long from = service.ModelFrom(nowSec);
                    var rows = store.Readings(from, nowSec + 1, RefitRows);
                    var next = DischargeModel.Learn(rows, config, nowSec, store.EventTimes("eco-on", from, nowSec + 1));
                    if (generation != config.RuntimeGeneration || config.EffectiveCapacityWh is null)
                    {
                        return null;
                    }
                    store.SetMeta(ModelKey, next.Format());
                    _model = next;
                }
                catch (Exception e) when (e is System.Data.Common.DbException or InvalidOperationException) { Once("model fit", e); }
            }
            return _model;
        }
    }

    /// <summary>True when an in-flight <see cref="Runtime"/> measurement may write <see cref="LearnedKey"/> (caller holds <c>_learnGate</c>).</summary>
    internal bool CanWriteLearned(long generation, long nowSec) =>
        generation == config.RuntimeGeneration && _learnedRead && _learnedGeneration == generation && config.EffectiveCapacityWh is not null
        && (_learned is null || nowSec - _learnedAt >= config.RateWindowMin * 60L || nowSec < _learnedAt);

    /// <summary>
    /// The battery time for the current reading: the fitted model when it rests on clean data, else the measured rate over
    /// the stored readings, else the formula. A clean window moves the learned efficiency by <see cref="LearnWeight"/>, at
    /// most once per rate window.
    /// </summary>
    internal RuntimeEstimate Runtime(Reading? current, DateTimeOffset now)
    {
        long nowSec = now.ToUnixTimeSeconds();
        long generation = config.RuntimeGeneration;
        var model = Model(nowSec);   // refits on mains too, so a cut that just ended is learned before the next one
        if (current is null || current.InAc > 0) return RuntimeEstimate.None;
        IReadOnlyList<HistoryRow> rows = [];
        try { if (config.RateWindowMin > 0) rows = store.History(service.DrainFrom(nowSec), nowSec + 1, 1); }
        catch (Exception e) when (e is System.Data.Common.DbException or InvalidOperationException) { Once("history read", e); }
        double? learned = Learned();
        var cut = Cut(model, rows, nowSec);
        var est = RuntimeEstimator.Estimate(current, rows, nowSec, config, learned, model, cut);
        if (est.MeasuredEfficiency is { } m)
        {
            lock (_learnGate)
            {
                if (CanWriteLearned(generation, nowSec))
                {
                    double next = Math.Round(RuntimeEstimator.Bound(RuntimeEstimator.Smooth(_learned, m, LearnWeight), config), 3);
                    try
                    {
                        store.SetMeta(LearnedKey, next.ToString("0.###", CultureInfo.InvariantCulture) + ";" + nowSec.ToString(CultureInfo.InvariantCulture));
                        (_learned, _learnedAt, _learnedRead) = (next, nowSec, true);
                    }
                    catch (Exception e) when (e is System.Data.Common.DbException or InvalidOperationException) { Once("meta write", e); }
                }
            }
        }
        return est;
    }

    /// <summary>
    /// Where the cut stands, read only for a model that knows eco (none in the history = no read, the loss model alone)
    /// and while eco can still come (the flag normal, no hold, not Max: eco already on means the load already shows it).
    /// </summary>
    private CutState? Cut(FittedRuntime? model, IReadOnlyList<HistoryRow> rows, long nowSec)
    {
        CutState? cut = null;
        if (model?.Eco is { Share: > 0 } && StationDecision.EcoMayCome(service.State, service.LastFlag?.View ?? FlagView.Unreadable)
            && DischargeModel.CutStartAt(rows, config) is { } start)
        {
            try { cut = new(start, store.EventTimes("eco-on", start - DischargeModel.EcoLeadSec, nowSec + 1).Count > 0); }
            catch (Exception e) when (e is System.Data.Common.DbException or InvalidOperationException) { Once("event read", e); }
        }
        return cut;
    }
}
