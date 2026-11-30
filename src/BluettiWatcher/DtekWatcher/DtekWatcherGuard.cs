using BluettiWatcher.Decision;
using BluettiWatcher.Storage;

namespace BluettiWatcher.DtekWatcher;

/// <summary>
/// The module's boundary, total: whatever the module does - while it is built, loads its state, hears a poll, is asked
/// for its view or runs - no exception reaches the host. A fault is logged once per distinct message per hour, raises one
/// <c>dtek-watcher-failed</c> event per streak (<c>module: type</c>), and the host carries on; the view is then
/// <c>none</c> with a note.
/// </summary>
internal sealed class DtekWatcherGuard : IDtekWatcher
{
    private static readonly TimeSpan SayAgainAfter = TimeSpan.FromHours(1);
    private const int MaxMessages = 32;

    private readonly IDtekStore _store;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private readonly IDtekWatcher? _inner;
    private readonly DtekSourceSettings _settings;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, DateTimeOffset> _said = new(StringComparer.Ordinal);
    private bool _faulted;

    /// <summary><paramref name="settings"/>: the source in force, shared with the module; null = read from the data directory.</summary>
    public DtekWatcherGuard(StationConfig config, IDtekStore store, TimeProvider time, Action<string> log, Func<IDtekWatcher> make, DtekSourceSettings? settings = null)
    {
        (_store, _time, _log) = (store, time, log);
        _settings = settings ?? new DtekSourceSettings(config, log);
        try { _inner = make(); }
        catch (Exception e) when (e is not OperationCanceledException) { Fault("start", e); }
    }

    /// <summary>The module as the service runs it: its own HTTP source, the service's store.</summary>
    public static DtekWatcherGuard Create(StationConfig config, StationStore store, TimeProvider time, Action<string> log)
    {
        var seam = new DtekStore(store);
        var settings = new DtekSourceSettings(config, log);
        // The source is built for the URL in force when a read needs it: a saved URL rebuilds it for the new host (rule 4).
        return new DtekWatcherGuard(config, seam, time, log, () => new DtekWatcherService(config, () => new DtekHttpSource(settings.Effective), seam, time, log, settings), settings);
    }

    public void Dispose()
    {
        try { _inner?.Dispose(); }
        catch (Exception e) when (e is not OperationCanceledException) { Fault("stop", e); }
    }

    private void Fault(string where, Exception e)
    {
        string type = e.GetType().Name;
        string message = $"dtek watcher: {where} failed: {type}: {DtekParser.Clean(e.Message, DtekSnapshot.MaxDetail)}";
        bool say, first;
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            say = !_said.TryGetValue(message, out var at) || now - at >= SayAgainAfter || now < at;
            if (say)
            {
                if (_said.Count >= MaxMessages) _said.Clear();
                _said[message] = now;
            }
            first = !_faulted;
            _faulted = true;
        }
        // Telling about a fault may fail too (the same locked database): then it stays untold, never thrown.
        try
        {
            if (say) _log(message);
            if (first) _store.AddEvent(now, "dtek-watcher-failed", $"module: {type}");
        }
        catch (Exception again) when (again is not OperationCanceledException)
        {
            // nothing more to tell it through
        }
    }

    private void Fine()
    {
        lock (_lock) _faulted = false;
    }

    /// <summary>
    /// The module's loop; while the module is off it stays alive waiting for the page's source to change (design.md §11
    /// rule 8), with no source and no request. A fault ends it.
    /// </summary>
    public async Task RunAsync(CancellationToken ct)
    {
        if (_inner is null) return;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var changed = _settings.NextWake;
                await _inner.RunAsync(ct);
                await changed.WaitAsync(ct);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException) { Fault("run", e); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // stopping with the service
        }
    }

    public void AfterPoll(StationState state)
    {
        if (_inner is null) return;
        try
        {
            _inner.AfterPoll(state);
            Fine();
        }
        catch (Exception e) when (e is not OperationCanceledException) { Fault("after a poll", e); }
    }

    public DtekView View(bool cut, double? hoursLeft, double? hoursToHibernate = null) => View(cut, hoursLeft, hoursToHibernate, null);

    public DtekView View(bool cut, double? hoursLeft, double? hoursToHibernate, double? soc)
    {
        try
        {
            if (!_settings.Effective.Enabled) return DtekView.Off();
            if (_inner is null) return DtekView.Broken(new PageNote(PageCodes.DtekNotStarted, "the module did not start: see the log"));
            var view = _inner.View(cut, hoursLeft, hoursToHibernate, soc);
            Fine();
            return view;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Fault("view", e);
            return DtekView.Broken(new PageNote(PageCodes.DtekModuleError, $"module error: {e.GetType().Name}", e.GetType().Name));
        }
    }

    /// <summary>Answers with the module on or off, and without a module that did not start.</summary>
    public DtekSourceView SourceView()
    {
        try
        {
            if (_inner is not null) return _inner.SourceView();
        }
        catch (Exception e) when (e is not OperationCanceledException) { Fault("source view", e); }
        var c = _settings.Effective;
        return new DtekSourceView(_settings.Url ?? "", c.DatasetUrl, false, null, "");
    }

    /// <summary>Saved through the shared settings even when the module did not start: the page's choice is never lost.</summary>
    public PageNote? SetSource(string url)
    {
        try { return _settings.Set(url); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Fault("source save", e);
            return new PageNote(PageCodes.OutageUrlSave, $"the address could not be saved: {e.GetType().Name}");
        }
    }

    public void Refresh()
    {
        try { _inner?.Refresh(); }
        catch (Exception e) when (e is not OperationCanceledException) { Fault("refresh", e); }
    }
}
