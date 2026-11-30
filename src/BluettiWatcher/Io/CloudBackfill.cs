using System.Globalization;
using BluettiWatcher.Storage;

namespace BluettiWatcher.Io;

/// <summary>
/// Fills the gaps of station.db from the cloud's own 5-minute history (design.md §4a): gaps of at least
/// <see cref="GapMinutes"/> without an accepted reading in the last <see cref="WindowDays"/> days, each local day asked
/// once, at most <see cref="CallsPerRun"/> calls a run and <see cref="CallsPerDay"/> a day. Runs after start, once a day
/// and after a gap in the live readings ends. Never in the poll path: a failed call is a log line and nothing else.
/// </summary>
internal sealed class CloudBackfill(StationConfig config, CloudHistoryReader reader, Func<string?, CancellationToken, Task<(string? Access, string? Serial, string Why)>> session,
    StationStore store, TimeProvider time, Action<string> log, Action? forgetSerial = null) : IDisposable
{
    public const int GapMinutes = 10;
    public const int WindowDays = 30;
    /// <summary>The newest minutes are left to the live poll and the cloud's upload delay.</summary>
    public const int LagMinutes = 10;
    internal const string CallsKey = "cloudHistoryCalls";
    internal const string DoneKey = "cloudHistoryDone";
    private const string DayFormat = "yyyy-MM-dd";
    /// <summary>"type;serial" of the last session: the next start's history needs no device-list read (<see cref="SavedSerial"/>).</summary>
    internal const string SerialKey = "cloudHistorySerial";

    /// <summary>The saved serial when it was saved for <paramref name="type"/>; another type's (or an untyped) one is never used.</summary>
    internal static string? SavedSerial(StationStore store, string type)
    {
        string[] parts = (store.GetMeta(SerialKey) ?? "").Split(';');
        return parts.Length == 2 && string.Equals(parts[0], type, StringComparison.OrdinalIgnoreCase) && parts[1].Length > 0 ? parts[1] : null;
    }
    /// <summary>The cloud's msgCode for an expired token.</summary>
    private const int ExpiredToken = 805;
    private static readonly TimeSpan DoneAfterDayEnd = TimeSpan.FromHours(1);
    private static readonly TimeSpan FirstRunAfter = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RunEvery = TimeSpan.FromDays(1);

    private readonly SemaphoreSlim _gapEnded = new(0, 1);
    private DateTimeOffset? _lastAccepted;

    public int CallsPerRun { get; init; } = 4;
    public int CallsPerDay { get; init; } = DefaultCallsPerDay;
    /// <summary>History calls a local day, the back-fill's and the live reading's together (<see cref="TryCountCall"/>).</summary>
    internal const int DefaultCallsPerDay = 40;

    /// <summary>
    /// Counts one history call in today's count (<see cref="CallsKey"/>), before the call so a crash mid-call still counts;
    /// false, nothing counted, when <paramref name="perDay"/> is reached.
    /// </summary>
    internal static bool TryCountCall(StationStore store, DateTimeOffset now, TimeZoneInfo zone, int perDay)
    {
        string today = TimeZoneInfo.ConvertTime(now, zone).ToString(DayFormat, CultureInfo.InvariantCulture);
        int calls = CallsToday(store, today);
        if (calls >= perDay) return false;
        store.SetMeta(CallsKey, Invariant($"{today} {calls + 1}"));
        return true;
    }

    private static int CallsToday(StationStore store, string today)
    {
        string[] calls = (store.GetMeta(CallsKey) ?? "").Split(' ');
        return calls.Length == 2 && string.Equals(calls[0], today, StringComparison.Ordinal) && int.TryParse(calls[1], NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0;
    }

    public void Dispose() => _gapEnded.Dispose();

    /// <summary>The service loop's view after each poll: an accepted reading after a gap wakes the back-fill.</summary>
    public void AfterPoll(DateTimeOffset? lastAccepted)
    {
        if (lastAccepted is not { } now) return;
        bool gapEnded = _lastAccepted is { } before && now - before >= TimeSpan.FromMinutes(GapMinutes);
        _lastAccepted = now;
        if (gapEnded && _gapEnded.CurrentCount == 0) _gapEnded.Release();
    }

    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(FirstRunAfter, time, ct);
            while (!ct.IsCancellationRequested)
            {
                try { await RunOnceAsync(ct); }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    log($"cloud history: run failed: {e.GetType().Name}");
                }
                await _gapEnded.WaitAsync(RunEvery, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // stopping
        }
    }

    /// <summary>One run. Returns the calls made.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        if (!config.CloudHistoryOn) return 0;
        var now = time.GetUtcNow();
        var zone = time.LocalTimeZone;
        long to = now.AddMinutes(-LagMinutes).ToUnixTimeSeconds();
        long from = Math.Max(now.AddDays(-WindowDays).ToUnixTimeSeconds(), store.FirstAt() ?? to);
        var gaps = store.Gaps(from, to, GapMinutes);
        if (gaps.Count == 0) return 0;
        var windowStart = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(from), zone).DateTime);
        var done = DoneDays(windowStart);
        var days = MissingDays(gaps, done, zone);
        if (days.Count == 0) return 0;

        string today = TimeZoneInfo.ConvertTime(now, zone).ToString(DayFormat, CultureInfo.InvariantCulture);
        var run = new Run(today, CallsToday(store, today), zone);
        foreach (var day in days)
        {
            if (CapReached(run)) break;
            if (!await EnsureSessionAsync(run, ct)) return run.Made;
            string label = day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
            if (await AskDayAsync(run, day, label, ct) is not { } answer) break;
            if (answer.Why.Length == 0)
            {
                StoreDay(answer, label, run.Calls, from, to, gaps);
                MarkDoneAfterDayEnd(done, day, now, zone);
            }
            else if (StopsRun(answer, label, run.Calls)) break;
        }
        return run.Made;
    }

    /// <summary>One run's calls: the count of today (read again before each call), the calls made, the session and whether it was refreshed.</summary>
    private sealed class Run(string today, int callsToday, TimeZoneInfo zone)
    {
        public string Today { get; } = today;
        public TimeZoneInfo Zone { get; } = zone;
        public int Calls { get; set; } = callsToday;
        public int Made { get; set; }
        public string? Access { get; set; }
        public string? Serial { get; set; }
        public bool Refreshed { get; set; }
    }

    private bool CapReached(Run run)
    {
        if (run.Calls >= CallsPerDay) { log(Invariant($"cloud history: the daily cap of {CallsPerDay} calls is reached; the other days wait for tomorrow")); return true; }
        return run.Made >= CallsPerRun;
    }

    private Task<HistoryDay> CallAsync(Run run, DateOnly day, CancellationToken ct)
    {
        // Read again: the live reading may have counted calls since this run started.
        run.Calls = CallsToday(store, run.Today) + 1;
        run.Made++;
        store.SetMeta(CallsKey, Invariant($"{run.Today} {run.Calls}"));   // counted before the call: a crash mid-call still counts
        return reader.PowerDayAsync(run.Access!, run.Serial!, day, run.Zone, ct);   // set by OpenSessionAsync before any call
    }

    /// <summary>The run's first call opens the session and saves its serial; false = the run stops (logged).</summary>
    private async Task<bool> EnsureSessionAsync(Run run, CancellationToken ct)
    {
        if (run.Access is not null) return true;
        if (await OpenSessionAsync(run, null, ct) is not { } sn) return false;
        SaveSerial(sn);
        return true;
    }

    /// <summary>The session's access and serial into <paramref name="run"/>; null (logged) when there is none.</summary>
    private async Task<string?> OpenSessionAsync(Run run, string? refused, CancellationToken ct)
    {
        var (a, sn, why) = await session(refused, ct);
        if (a is null || sn is null) { log($"cloud history: not run - {why}"); return null; }
        (run.Access, run.Serial) = (a, sn);
        return sn;
    }

    /// <summary>
    /// The day's answer. The token refused: refreshed once a run, then the same day asked once more. Null = the run stops
    /// (no session, or the cap reached before the second ask).
    /// </summary>
    private async Task<HistoryDay?> AskDayAsync(Run run, DateOnly day, string label, CancellationToken ct)
    {
        var answer = await CallAsync(run, day, ct);
        if (answer.MsgCode != ExpiredToken || run.Refreshed) return answer;
        log(Invariant($"cloud history: {label} - {answer.Why} (calls today {run.Calls}/{CallsPerDay}); the token is refreshed and the day asked again"));
        run.Refreshed = true;
        if (await OpenSessionAsync(run, run.Access, ct) is null) return null;
        if (CapReached(run)) return null;
        return await CallAsync(run, day, ct);
    }

    /// <summary>A day the API answered with a reason: logged; true = the run stops (the API refused), false = the next day is asked.</summary>
    private bool StopsRun(HistoryDay answer, string label, int callsToday)
    {
        log(Invariant($"cloud history: {label} - {answer.Why} (calls today {callsToday}/{CallsPerDay})"));
        if (answer.MsgCode is null) return false;
        if (answer.MsgCode is not (0 or ExpiredToken)) ForgetRefusedSerial();
        return true;   // the API refused (still an expired token, ...): the next run asks again
    }

    /// <summary>The days a past run filled for good, inside the window; an unreadable entry reads as a day before it.</summary>
    private HashSet<DateOnly> DoneDays(DateOnly windowStart) =>
        (store.GetMeta(DoneKey) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => DateOnly.TryParseExact(s, DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : DateOnly.MinValue)
            .Where(d => d >= windowStart).ToHashSet();

    /// <summary>Each local day a gap touches and no past run filled, newest first.</summary>
    private static SortedSet<DateOnly> MissingDays(List<(long From, long To)> gaps, HashSet<DateOnly> done, TimeZoneInfo zone)
    {
        var days = new SortedSet<DateOnly>(Comparer<DateOnly>.Create((a, b) => b.CompareTo(a)));   // newest first
        foreach (var (s, e) in gaps)
            for (var d = LocalDay(s, zone); d <= LocalDay(e - 1, zone); d = d.AddDays(1))
                if (!done.Contains(d)) days.Add(d);
        return days;
    }

    private void SaveSerial(string sn)
    {
        string saved = $"{config.Station.Model};{sn}";
        if (!string.Equals(store.GetMeta(SerialKey), saved, StringComparison.Ordinal)) store.SetMeta(SerialKey, saved);
    }

    /// <summary>Not the token: the serial may be another station's. The next run reads the device list again.</summary>
    private void ForgetRefusedSerial()
    {
        store.SetMeta(SerialKey, "");
        forgetSerial?.Invoke();
        log("cloud history: the API refused the station's serial; the device list is read again next run");
    }

    /// <summary>The day's points inside the gaps go into station.db; an hourly day is skipped.</summary>
    private void StoreDay(HistoryDay answer, string label, int callsToday, long from, long to, List<(long From, long To)> gaps)
    {
        if (answer.Hourly)
        {
            log(Invariant($"cloud history: {label} - the cloud keeps only hourly points for this day: skipped (calls today {callsToday}/{CallsPerDay})"));
            return;
        }
        var inGaps = answer.Points.Where(p => p.At.ToUnixTimeSeconds() is var t && t >= from && t < to && gaps.Any(g => t >= g.From && t < g.To));
        int added = store.AddCloudHistory(inGaps);
        log(Invariant($"cloud history: {label} - {answer.Points.Count} points, {added} rows added (calls today {callsToday}/{CallsPerDay})"));
    }

    /// <summary>A day an hour past its end is filled for good: no later run asks it again.</summary>
    private void MarkDoneAfterDayEnd(HashSet<DateOnly> done, DateOnly day, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (now < DayEnd(day, zone) + DoneAfterDayEnd) return;
        done.Add(day);
        store.SetMeta(DoneKey, string.Join(',', done.Order().Select(d => d.ToString(DayFormat, CultureInfo.InvariantCulture))));
    }

    private static DateOnly LocalDay(long unix, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(unix), zone).DateTime);

    /// <summary>The local midnight after <paramref name="day"/>; a midnight the clock skips counts from the hour after it.</summary>
    private static DateTimeOffset DayEnd(DateOnly day, TimeZoneInfo zone)
    {
        var midnight = day.AddDays(1).ToDateTime(TimeOnly.MinValue);
        if (zone.IsInvalidTime(midnight)) midnight = midnight.AddHours(1);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(midnight, zone), TimeSpan.Zero);
    }

    private static string Invariant(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
