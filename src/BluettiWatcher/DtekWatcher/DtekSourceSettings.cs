namespace BluettiWatcher.DtekWatcher;

/// <summary>
/// The effective schedule source (design.md §11 rules 8, 30): the page's URL when one is saved (the module on), else
/// <c>dtekWatcher</c> as configured. Each change bumps <see cref="Generation"/> (a read started under an older one is
/// dropped) and wakes the loop. The file write and the switch in memory are one critical section: disk and memory name
/// the same URL; a write that throws changes nothing in memory.
/// </summary>
internal sealed class DtekSourceSettings
{
    private readonly StationConfig _config;
    private readonly Action<string> _log;
    private readonly Lock _lock = new();
    private string? _url;
    private DtekConfig? _effective;
    private long _generation;
    private TaskCompletionSource _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Reads the saved override from the data directory.</summary>
    public DtekSourceSettings(StationConfig config, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(config);
        (_config, _log) = (config, log);
        _url = DtekSourceFile.Read(config.DataDir, log);
        _effective = _url is null ? null : config.DtekWatcher.WithSource(_url);
    }

    /// <summary>The page's URL; null = none saved.</summary>
    public string? Url { get { lock (_lock) return _url; } }

    /// <summary><c>dtekWatcher</c> with the page's URL in force, or as configured.</summary>
    public DtekConfig Effective { get { lock (_lock) return _effective ?? _config.DtekWatcher; } }

    public string EffectiveUrl => Effective.DatasetUrl;

    public long Generation { get { lock (_lock) return _generation; } }

    /// <summary>Completes at the next <see cref="Wake"/>; taken before the work it should interrupt, so no wake is lost.</summary>
    public Task NextWake { get { lock (_lock) return _wake.Task; } }

    public void Wake()
    {
        TaskCompletionSource woken;
        lock (_lock)
        {
            woken = _wake;
            _wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        woken.TrySetResult();
    }

    /// <summary>
    /// Saves the page's URL ("" removes it: config.json applies again, never turning a config-enabled module off). null =
    /// saved; else the refusal with its code (<see cref="PageCodes.OutageUrlSave"/> when the file could not be written).
    /// </summary>
    public PageNote? Set(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        string u = url.Trim();
        if (u.Length > 0 && DtekConfig.SourceRefusal(u) is { } refusal) return refusal;
        lock (_lock)
        {
            try
            {
                if (u.Length == 0) DtekSourceFile.Delete(_config.DataDir);
                else DtekSourceFile.Write(_config.DataDir, u);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log($"dtek watcher: {DtekSourceFile.FileName} not saved: {e.GetType().Name}: {e.Message}");
                return new PageNote(PageCodes.OutageUrlSave, $"the address could not be saved: {e.GetType().Name}");
            }
            _url = u.Length == 0 ? null : u;
            _effective = _url is null ? null : _config.DtekWatcher.WithSource(_url);
            _generation++;
        }
        _log(u.Length == 0 ? "dtek watcher: the page's schedule source removed: config.json applies" : $"dtek watcher: the schedule source set on the page: {u}");
        Wake();
        return null;
    }
}
