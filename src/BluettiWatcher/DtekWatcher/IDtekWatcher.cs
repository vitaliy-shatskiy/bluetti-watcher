using BluettiWatcher.Decision;

namespace BluettiWatcher.DtekWatcher;

/// <summary>
/// All the host knows of the DTEK Watcher module: start it, tell it what a poll saw, ask what to show, and the page's
/// schedule source. Nothing comes back into the station's decision; taking the module out means dropping these calls.
/// </summary>
internal interface IDtekWatcher : IDisposable
{
    /// <summary>Runs until the token stops it; returns at once when the module is off.</summary>
    Task RunAsync(CancellationToken ct);

    /// <summary>The hook for "a cut began" and "mains is back": the state as the poll left it, read and never changed.</summary>
    void AfterPoll(StationState state);

    /// <summary>The module's object for /api/now. <paramref name="hoursToHibernate"/>: the battery estimate down to the hibernate level, null = unknown.</summary>
    DtekView View(bool cut, double? hoursLeft, double? hoursToHibernate = null);

    /// <summary>The same with the last reading's state of charge (<c>socAtReturn</c>); a module without the forecast answers the view without it.</summary>
    DtekView View(bool cut, double? hoursLeft, double? hoursToHibernate, double? soc) => View(cut, hoursLeft, hoursToHibernate);

    /// <summary>GET /api/settings/outage-schedule; a module without a page source answers none.</summary>
    DtekSourceView SourceView() => new("", "", false, null, "");

    /// <summary>PUT /api/settings/outage-schedule: null = saved, else the refusal with its code.</summary>
    PageNote? SetSource(string url) => new(PageCodes.OutageUrlSave, "this module takes no page source");

    /// <summary>POST /api/settings/outage-schedule/refresh: a dataset read on the next loop pass.</summary>
    void Refresh()
    {
        // a module without a page source has nothing to read
    }
}
