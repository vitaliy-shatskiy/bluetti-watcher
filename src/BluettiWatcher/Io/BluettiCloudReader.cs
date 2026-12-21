using BluettiWatcher.Decision;

namespace BluettiWatcher.Io;

/// <summary>
/// The BLUETTI cloud as the fallback reading (design.md §4 Cloud fallback), with the token of the official Home Assistant integration.
/// READ ONLY, FOREVER, as the Bluetooth path: the only calls are the device list (GET, for the serial), the live state
/// (getDeviceLastAlive, the official app's read), the token refresh (POST) and, through <see cref="CloudHistoryReader"/>'s
/// own allow-list, the history's power curve; no control, fulfillment or bind call exists here. No token ever reaches a log line: a failure names its kind only.
/// </summary>
internal sealed partial class BluettiCloudReader(StationConfig config, HttpMessageHandler handler, TimeProvider time, Action<string> log) : IStationReader, IDisposable
{
    // Not secrets: the public client values shipped in BLUETTI's official Home Assistant integration
    // (github.com/bluetti-official/bluetti-home-assistant, custom_components/bluetti/profile/application.yaml).
    // ClientSecret is base64("HomeAssistant"). Access comes only from the user's own token (cloud-token.json, never in the repo).
    private const string DevicesUrl = "https://gw.bluettipower.com/api/bluiotdata/ha/v2/devices";
    // The official app's live read: the device list answers every value 0 for some stations while they run (design.md §4 AC2b).
    private const string LastAliveUrl = "https://gw.bluettipower.com/api/bluiotdata/realtime/v1/getDeviceLastAlive";
    internal const string TokenUrl = "https://sso.bluettipower.com/oauth2/token";
    internal const string AppKey = "19974C15BCCBC91B21A8BA71BF5";
    internal const string AppVer = "1.0.5";
    internal const string ClientId = "HomeAssistant";
    internal const string ClientSecret = "SG9tZUFzc2lzdGFudA==";
    private const int Expired = 805;
    private static readonly TimeSpan RefreshAhead = TimeSpan.FromDays(3);
    private static readonly TimeSpan EarlyRefreshHold = TimeSpan.FromHours(1);

    private readonly HttpClient _http = new(handler, disposeHandler: false) { Timeout = System.Threading.Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 1 << 20 };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset? _earlyRefreshFailedAt;
    /// <summary>A token pair the server issued that could not be written yet: used, and saved again each poll until it is.</summary>
    private CloudToken? _unsaved;
    /// <summary>The station's serial from the last device list: the history API's <c>deviceSn</c>, never logged.</summary>
    private string? _serial;
    private double? _staleSoc;
    private DateTimeOffset? _staleSocSince;
    /// <summary>
    /// The refresh token the server refused (HTTP 400, 401 or 403: a dead grant, not a hiccup) and when; until a new sign-in
    /// or <see cref="RefusedHold"/> passes it is not sent again, nor a read with the access token that answered 805.
    /// Only compared, never logged.
    /// </summary>
    private volatile Refusal? _refused;
    /// <summary>The last read's outcome for <see cref="Status"/>; null = no read since the start or the last sign-in.</summary>
    private volatile Outcome? _outcome;
    internal static readonly TimeSpan RefusedHold = TimeSpan.FromHours(6);

    private sealed record Refusal(string Refresh, string? DeadAccess, int Http, DateTimeOffset At);
    private sealed record Outcome(bool Ok, string Why, DateTimeOffset At);

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The serial a device list gave before this start (station.db, <see cref="CloudBackfill.SerialKey"/>): the history
    /// session then needs no device-list read, which the cloud may leave unanswered. A device list read later replaces it.
    /// </summary>
    public string? KnownSerial
    {
        get => _serial;
        init => _serial = value is { Length: > 0 } ? value : null;
    }

    /// <summary>The service's reader: it starts with the serial saved for its own station type (<see cref="CloudBackfill.SavedSerial"/>).</summary>
    internal static BluettiCloudReader ForService(StationConfig config, HttpMessageHandler handler, TimeProvider time, Action<string> log, Storage.StationStore store,
        CloudHistoryReader? history = null) =>
        new(config, handler, time, log) { KnownSerial = CloudBackfill.SavedSerial(store, config.Station.Model), History = history, Store = store };

    /// <summary>The history API the all-zero device list falls back to (design.md §4 AC2b); null = that answer is a miss.</summary>
    internal CloudHistoryReader? History { get; init; }
    /// <summary>Holds the daily history call count shared with <see cref="CloudBackfill"/>; null = no history call.</summary>
    internal Storage.StationStore? Store { get; init; }

    /// <summary>The history API refused the serial, or the station changed: the next read takes the device list again.</summary>
    internal void ForgetSerial() => (_serial, _noDevice) = (null, null);

    private volatile string? _noDevice;

    /// <summary>The last device list held no device of the station's model: why, in English; null otherwise or before one was read.</summary>
    internal string? NoDevice => _noDevice;

    public void Dispose()
    {
        _http.Dispose();
        _gate.Dispose();
    }

    public async Task<Reading?> ReadAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var (r, why) = await ReadOnceAsync(ct);
            // A miss for no live state is said once per outage (ReadOnceAsync), not each poll.
            if (r is null && !why.StartsWith(NoLiveState, StringComparison.Ordinal)) log($"cloud: no reading - {why}");
            _outcome = new Outcome(r is not null, why, time.GetUtcNow());
            return r;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// The cloud's state for the page and /api/health (design.md §4 Cloud state): off (the source never calls it) ·
    /// signed-out (no token file) · sign-in-needed (the server refused the refresh token) · error (the last read failed) ·
    /// ok. The detail names the reason, never a token.
    /// </summary>
    public CloudStatus Status()
    {
        if (config.PageEnabled is { } on)
        {
            if (!on.Contains(SourceModule.CloudId, StringComparer.Ordinal)) return new CloudStatus("off", "the cloud is switched off", null);
        }
        else if (config.Source == ReadingSource.Bluetooth) return new CloudStatus("off", "the reading source is Bluetooth only", null);
        else if (config.Source == ReadingSource.Auto && config.CloudEnabled == false) return new CloudStatus("off", "cloudEnabled is false", null);
        return AccountStatus();
    }

    /// <summary>
    /// <see cref="Status"/> without the switch: whether the cloud could be read if it were on. The source module's problem
    /// comes from it, so a switched-off cloud reports the same problem as a switched-on one.
    /// </summary>
    public CloudStatus AccountStatus()
    {
        if (!File.Exists(config.CloudTokenFile)) return new CloudStatus("signed-out", "no token: sign in to the BLUETTI cloud", null);
        // the page words the state itself; Until is when the access token runs out (a refresh moves it on)
        var (t, why) = LoadToken();
        DateTimeOffset? until = t?.ExpiresAt;
        if (_refused is { } refused)
            return new CloudStatus("sign-in-needed", Invariant($"the token refresh was refused (HTTP {refused.Http}): sign in again"), refused.At, until);
        if (_outcome is { } o) return o.Ok ? new CloudStatus("ok", "the last read answered", o.At, until) : new CloudStatus("error", o.Why, o.At, until);
        if (t is null) return new CloudStatus("error", why, null);
        string validity = t.ExpiresAt > time.GetUtcNow() ? "is valid until" : "expired at";
        return new CloudStatus("ok", Invariant($"signed in, not read yet; the access token {validity} {t.ExpiresAt:yyyy-MM-dd'T'HH:mm:ss'Z'}"), null, until);
    }

    /// <summary>A token pair older than this is refreshed by <see cref="KeepAliveAsync"/> even when no read needs the cloud.</summary>
    internal static readonly TimeSpan KeepAliveEvery = TimeSpan.FromDays(1);
    private DateTimeOffset? _keepAliveFailedAt;

    /// <summary>
    /// design.md §4 AC11: under the auto source a healthy Bluetooth never calls the cloud, so without this the pair is never
    /// refreshed and lapses unnoticed. When the source allows the cloud and a token exists, a pair issued
    /// <see cref="KeepAliveEvery"/> ago (or expiring within <see cref="RefreshAhead"/>) is refreshed; a refused refresh
    /// turns the state to sign-in-needed and is held as any refusal; another failure waits an hour.
    /// </summary>
    internal async Task KeepAliveAsync(CancellationToken ct)
    {
        if (!config.CloudOn) return;
        await _gate.WaitAsync(ct);
        try
        {
            var (token, _) = CurrentToken();
            if (token is null || HeldRefusal(token) is not null) return;
            var now = time.GetUtcNow();
            bool due = token.ExpiresAt - now < RefreshAhead || now - DateTimeOffset.FromUnixTimeSeconds(token.CreatedAt) >= KeepAliveEvery;
            if (!due || (_keepAliveFailedAt is { } failedAt && now - failedAt < EarlyRefreshHold)) return;
            var (fresh, why) = await RefreshAsync(token, ct);
            if (fresh is not null)
            {
                _keepAliveFailedAt = null;
                log("cloud: the token was refreshed (daily keep-alive)");
                return;
            }
            _keepAliveFailedAt = now;
            _outcome = new Outcome(false, $"the daily token refresh failed - {why}", now);
            log($"cloud: the daily token refresh failed - {why}");
        }
        finally { _gate.Release(); }
    }

    /// <summary>Runs <see cref="KeepAliveAsync"/> once an hour until <paramref name="ct"/> ends; one failure never stops it.</summary>
    internal async Task RunKeepAliveAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await KeepAliveAsync(ct); }
            catch (Exception e) when (e is not OperationCanceledException) { log($"cloud: keep-alive failed: {e.GetType().Name}"); }
            try { await Task.Delay(TimeSpan.FromHours(1), time, ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>
    /// A new sign-in (<paramref name="token"/>) or a sign-out (null): the token file is written or deleted under the reader's
    /// lock, so no read in flight writes an older refreshed pair over it; what the reader held for the old token is dropped.
    /// Throws IOException / UnauthorizedAccessException when the file cannot be written or deleted.
    /// </summary>
    internal async Task ReplaceTokenAsync(CloudToken? token, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            string path = config.CloudTokenFile;
            if (token is null) File.Delete(path);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                Save(path, token);
            }
            _unsaved = null;
            _refused = null;
            _outcome = null;
            _noDevice = null;   // another account: its device list is read anew
            _models.Forget();
            _earlyRefreshFailedAt = null;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// design.md §4 AC2: the live state from getDeviceLastAlive (the device list is read only while no serial is known);
    /// no live state in it falls to the history's newest point (AC2b), said once per outage.
    /// </summary>
    private async Task<(Reading? Reading, string Why)> ReadOnceAsync(CancellationToken ct)
    {
        if (_serial is null)
        {
            var (_, listWhy) = await WithTokenAsync(DevicesAsync, ct);
            if (_serial is null) return (null, listWhy.Length > 0 ? listWhy : $"no {config.Station.Model} serial in the cloud answer");
        }
        string serial = _serial;
        var (answer, why) = await WithTokenAsync((access, c) => LastAliveAsync(access, serial, c), ct);
        if (why.StartsWith(NoLiveState, StringComparison.Ordinal))
        {
            if (!_noLiveState) log($"cloud: {why}");
            _noLiveState = true;
            (answer, why) = await NewestHistoryAsync(why, ct);
        }
        else if (answer is not null)
        {
            _noLiveState = false;
            _historyNote = null;
        }
        if (answer is null) return (null, why);
        return Stale(answer, time.GetUtcNow()) is { } stale ? (null, stale) : (answer, "");
    }

    /// <summary>A live state that is no reading (every field null, no SOC, too old): a plain miss unless the history replaces it (design.md §4 AC2b).</summary>
    internal const string NoLiveState = "no live state from getDeviceLastAlive";
    /// <summary>The source of a reading taken from the cloud history's newest point.</summary>
    internal const string HistorySource = "cloud-history";
    /// <summary>At most one history call this often for the live reading; between calls the last newest point is used.</summary>
    internal static readonly TimeSpan HistoryEvery = TimeSpan.FromMinutes(5);
    private bool _noLiveState;
    private string? _historyNote;
    private HistoryPoint? _historyPoint;
    private DateTimeOffset? _historyCalledAt;

    /// <summary>
    /// design.md §4 AC2b: with getDeviceLastAlive answering no live state (<paramref name="liveWhy"/>), the history's newest
    /// point of today is the reading while it is no older than cloudHistoryMaxAgeMin; older, missing, or no call allowed (the
    /// 5-minute spacing keeps the last answer, the daily cap is shared with the back-fill) is a miss. Its outcome is logged when it changes.
    /// </summary>
    private async Task<(Reading? Reading, string Why)> NewestHistoryAsync(string liveWhy, CancellationToken ct)
    {
        int maxAge = config.CloudHistoryMaxAgeMin;
        if (History is null || Store is null || maxAge <= 0 || config.CloudHistory == false || _serial is not { } serial) return (null, liveWhy);
        (Reading? Reading, string Why) HistoryMiss(string why)
        {
            HistoryNote(why);
            return (null, $"{liveWhy}; {why}");
        }
        var now = time.GetUtcNow();
        var zone = time.LocalTimeZone;
        if (_historyCalledAt is not { } called || now - called >= HistoryEvery)
        {
            var (token, why) = CurrentToken();
            if (token is null) return HistoryMiss(why);
            if (!CloudBackfill.TryCountCall(Store, now, zone, CloudBackfill.DefaultCallsPerDay))
                return HistoryMiss(Invariant($"the daily cap of {CloudBackfill.DefaultCallsPerDay} history calls is reached"));
            _historyCalledAt = now;
            var day = await History.PowerDayAsync(token.Access, serial, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime), zone, ct);
            _historyPoint = day.Points.MaxBy(p => p.At);
            if (day.Why.Length > 0) return HistoryMiss($"the history answered: {day.Why}");
        }
        if (_historyPoint is not { } point) return HistoryMiss("the history has no point today");
        if (now - point.At > TimeSpan.FromMinutes(maxAge)) return HistoryMiss(Invariant($"the history's newest point is older than {maxAge} min"));
        HistoryNote("its newest point is the reading");
        return (new Reading(point.Soc, point.InAc, point.OutAc, DerivedMode(point.InAc, point.OutAc, point.OutAc > 0), point.InDc, point.OutDc, Source: HistorySource), "");
    }

    private void HistoryNote(string text)
    {
        if (string.Equals(text, _historyNote, StringComparison.Ordinal)) return;
        _historyNote = text;
        log($"cloud history (live): {text}");
    }

    /// <summary>
    /// design.md §4 AC9: the cloud may serve a frozen cache with the device online. Off mains under a real load the SOC must move:
    /// unchanged for staleAfterMin it is a miss. The clock of an SOC value starts with the first reading off mains under load
    /// that gave it: an SOC held at full on mains for hours is not stale at the cut.
    /// </summary>
    private string? Stale(Reading r, DateTimeOffset now)
    {
        bool loaded = config.StaleAfterMin > 0 && r.InAc == 0 && r.OutAc >= config.StaleLoadW;
        if (!loaded) { _staleSocSince = null; return null; }
        if (_staleSocSince is null || r.Soc != _staleSoc) { _staleSoc = r.Soc; _staleSocSince = now; }
        var held = now - _staleSocSince.Value;
        return held >= TimeSpan.FromMinutes(config.StaleAfterMin)
            ? Invariant($"cloud reading stale: SOC {r.Soc} % unchanged for {(int)held.TotalMinutes} min at {r.OutAc} W out, no AC input")
            : null;
    }
}
