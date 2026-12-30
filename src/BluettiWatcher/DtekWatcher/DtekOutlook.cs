using System.Globalization;

namespace BluettiWatcher.DtekWatcher;

/// <summary>
/// Pure: the next planned outage, the expected return during a cut and whether the battery lasts until it. It informs
/// only: nothing here is read by the decision.
/// </summary>
internal static class DtekOutlook
{
    private static string Day(DateTime d) => d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    internal static string Stamp(DateTimeOffset at, TimeZoneInfo tz) => TimeZoneInfo.ConvertTime(at, tz).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// The house's queues: the configured list, else the ones the site's address answer named (saved), else the only queue
    /// of the schedule in use (design.md §11 rule 33; several = none inferred), else none.
    /// </summary>
    public static (IReadOnlyList<string> Queues, string Source) HouseQueues(DtekConfig config, DtekSnapshot snap)
    {
        string[] configured = [.. (config.Queues ?? []).Where(q => !string.IsNullOrWhiteSpace(q)).Select(q => q.Trim()).Distinct(StringComparer.Ordinal)];
        if (configured.Length > 0) return (configured, "config");
        if (snap.House is { Queues.Length: > 0 } h) return (h.Queues, "site");
        return snap.Schedule?.Days.SelectMany(d => d.Queues.Keys).Distinct(StringComparer.Ordinal).ToList() is [var only] ? ([only], "schedule") : ([], "");
    }

    /// <summary>
    /// <c>dtekWatcher.group</c> as a queue name; null when it is not set. A set of queues is one name, its members joined
    /// with + in the configured order ("GPV1.1+GPV2.1"): the outlook, the matching and the lateness read it as the union.
    /// </summary>
    public static string? Manual(DtekConfig config) =>
        string.IsNullOrWhiteSpace(config.Group) || DtekTime.Members(config.Group.Trim()) is not { Count: > 0 } members ? null : string.Join(DtekTime.SetJoin, members);

    /// <summary>The members of a queue name the outlook follows: a set's queues, or the queue alone; none for null.</summary>
    public static IReadOnlyList<string> MembersOf(string? queue) => queue is null ? [] : DtekTime.Members(queue);

    /// <summary>The members of <paramref name="queue"/> whose own planned-off windows overlap <paramref name="w"/>: where an interval of a set came from.</summary>
    public static IReadOnlyList<string> From(DtekSchedule s, string queue, DtekWindow w, TimeZoneInfo tz)
    {
        var members = DtekTime.Members(queue);
        return members.Count < 2 ? members : [.. members.Where(m => DtekTime.Windows(s, m, DtekSlot.Off, tz).Exists(x => x.Start < w.End && x.End > w.Start))];
    }

    /// <summary>The queues a real cut is compared with: the house's, and the manual one even when it is not among them.</summary>
    public static IReadOnlyList<string> Compared(DtekConfig config, DtekSnapshot snap)
    {
        var house = HouseQueues(config, snap).Queues;
        return Manual(config) is { } manual && !house.Contains(manual, StringComparer.Ordinal) ? [.. house, manual] : house;
    }

    /// <summary>The queue the real cuts refuted this manual queue for; null while it stands or none is set.</summary>
    public static string? RefutedBy(DtekConfig config, DtekSnapshot snap) =>
        Manual(config) is { } manual && snap.Hint is { RefutedBy: { } by } h && string.Equals(h.Group, manual, StringComparison.Ordinal) ? by : null;

    /// <summary>Cuts in a row that contradict the manual queue so far; 0 without one or once it is refuted.</summary>
    public static int Contradictions(DtekConfig config, DtekSnapshot snap) =>
        Manual(config) is { } manual && snap.Hint is { RefutedBy: null } h && string.Equals(h.Group, manual, StringComparison.Ordinal) ? h.Count : 0;

    /// <summary>
    /// The queue the outlook follows and where it came from. The manual one while the real cuts have not refuted it
    /// (origin <c>manual</c>); else the matched one, else the house's only queue (origin <c>detected</c>, or
    /// <c>manual-refuted</c> when a manual queue was refuted, with or without a queue found since).
    /// </summary>
    public static (string? Queue, string Source, string Origin) QueueOf(DtekConfig config, DtekSnapshot snap)
    {
        bool refuted = RefutedBy(config, snap) is not null;
        if (Manual(config) is { } manual && !refuted) return (manual, "config", "manual");
        string origin = refuted ? "manual-refuted" : "detected";
        var house = HouseQueues(config, snap).Queues;
        if (snap.Match.Fixed is { } f && house.Contains(f, StringComparer.Ordinal)) return (f, "matched", origin);
        if (house is [var only]) return (only, "single", origin);
        return (null, "", refuted ? origin : "");
    }

    /// <summary>The queues whose windows are shown: the one followed, else all the house's.</summary>
    public static IReadOnlyList<string> Shown(DtekConfig config, DtekSnapshot snap) =>
        QueueOf(config, snap).Queue is { } q ? [q] : HouseQueues(config, snap).Queues;

    public static string SourceState(bool on, DateTimeOffset? triedAt, string error)
    {
        if (!on || triedAt is null) return "off";
        if (error.Length == 0) return "ok";
        return string.Equals(error, "blocked", StringComparison.Ordinal) ? "blocked" : "failed";
    }

    /// <summary>
    /// <paramref name="cut"/>: the service counts a cut as running. <paramref name="hoursLeft"/>: the battery estimate to empty at
    /// the current load, null = unknown. <paramref name="soc"/>: the last reading's state of charge, null = unknown.
    /// </summary>
    public static DtekView Compute(DtekConfig config, DtekSnapshot snap, bool cut, double? hoursLeft, TimeProvider time, TimeZoneInfo tz, double? hoursToHibernate = null, double? soc = null)
    {
        if (!config.Enabled) return DtekView.Off();
        if (config.Problem() is { } problem) return DtekView.Off(new PageNote(PageCodes.DtekConfig, problem, problem));
        var now = time.GetUtcNow();
        var (house, houseSource) = HouseQueues(config, snap);
        var (queue, source, origin) = QueueOf(config, snap);
        var shown = Shown(config, snap);
        var schedule = shown.Count > 0 && DtekTime.Covers(snap.Schedule, now, tz) ? snap.Schedule : null;
        var confirmed = ConfirmedAt(snap);
        var staleSince = schedule is not null && now - confirmed > TimeSpan.FromMinutes(config.StaleAfterMin) ? confirmed : null;
        string state = StateOf(schedule, staleSince is not null);
        string datasetState = SourceState(true, snap.DatasetTriedAt, snap.DatasetError);
        string siteState = SourceState(config.Site, snap.SiteTriedAt, snap.SiteError);

        var notes = new List<PageNote>();
        AddScheduleNotes(notes, config, shown, schedule, staleSince, tz);
        AddManualNotes(notes, config, snap, house);
        AddSourceNotes(notes, snap, schedule, datasetState, siteState);

        NextOutage? next = null;
        DateTimeOffset? back = null, upcoming = null;
        var days = new List<DtekQueueDays>();
        var today = TimeZoneInfo.ConvertTime(now, tz).Date;
        if (schedule is not null)
        {
            foreach (var q in shown)
            {
                var planned = DtekTime.Windows(schedule, q, DtekSlot.Off, tz);
                next = Earlier(next, schedule, q, planned, now, tz);
                upcoming = Upcoming(upcoming, planned, now);
                back = Later(back, planned, cut, now);
                days.Add(QueueDays(schedule, q, planned, today, tz));
            }
        }

        var (plannedReturn, overdueMin) = Overdue(snap, shown, cut, back, now, tz);
        // A plan that is not or may not be in force, or not confirmed for long, says when it meant power to be back, never that it will be.
        bool? emergency = EmergencyNow(snap, now);
        if (emergency == true) overdueMin = null;
        if (emergency != false || staleSince is not null) back = null;

        var (h, outageStartAt, outageEndAt) = SiteOutage(snap, cut, tz);
        // The plan first; with no planned window for this cut, the end the site itself gives for the running outage.
        back = SiteBack(back, cut, outageStartAt, outageEndAt, now);

        // The estimate bounded: not a number or negative is unknown; past MaxHours is MaxHours.
        double? hours = Bounded(hoursLeft), toHibernate = Bounded(hoursToHibernate);
        string? lasts = Lasts(cut, hours, back, now);

        return new DtekView(state, string.Join(" · ", notes.Select(n => n.Text)), snap.Schedule?.Source ?? "", snap.Schedule?.Update ?? "", snap.Schedule?.CollectedAt, datasetState, siteState,
            house, houseSource, queue, source, origin, Contradictions(config, snap), next?.Start, next?.End, next?.Queue, cut ? back : null,
            h?.Kind ?? "", SiteText(outageStartAt, h?.StartText, tz), SiteText(outageEndAt, h?.EndText, tz), outageEndAt, lasts,
            Day(today), Day(today.AddDays(1)), days)
        {
            Notes = notes,
            CheckedAt = confirmed,
            Emergency = emergency,
            SiteUrl = SiteUrl(config),
            Overdue = overdueMin is not null,
            OverdueMin = overdueMin,
            PlannedReturn = plannedReturn,
            BatteryUntil = cut && toHibernate is > 0 ? now.AddHours(toHibernate.Value) : null,
            PlanChanges = cut && snap.OpenCut is { } changing ? changing.PlanChanges : 0,
            LateBackMin = Median(snap.Late),
            LateCuts = snap.Late.Count,
            QueueSet = MembersOf(queue),
            NextQueues = next?.Queues ?? [],
            UpcomingStart = upcoming,
            Planned = Planned(snap, shown, now, tz),
            SocAtReturn = SocAtReturn(lasts, soc, hours, back, now),
        };
    }

    /// <summary>The next planned outage: its window, the queue it is of and, for a set, the members it came from.</summary>
    private sealed record NextOutage(DateTimeOffset Start, DateTimeOffset End, string Queue, IReadOnlyList<string> Queues);

    /// <summary>
    /// When the schedule in use was last confirmed (design.md §11 rule 16): its collection, or the later check of the dataset's
    /// collector. The dataset is published again only when the schedule changes, so its collection time alone is no age.
    /// </summary>
    private static DateTimeOffset? ConfirmedAt(DtekSnapshot snap)
    {
        if (snap.Schedule is not { } s) return null;
        return snap.DatasetCheckedAt > s.CollectedAt ? snap.DatasetCheckedAt : s.CollectedAt;
    }

    /// <summary>An announcement of emergency outages not confirmed for longer than this is no longer claimed.</summary>
    private static readonly TimeSpan EmergencyFor = TimeSpan.FromHours(24);

    /// <summary>The announcement as it stands now; null = the source cannot tell whether the schedules are in force.</summary>
    private static bool? EmergencyNow(DtekSnapshot snap, DateTimeOffset now)
    {
        if (snap.EmergencyAt is not { } at || snap.Emergency == false) return false;
        return now - (snap.DatasetCheckedAt > at ? snap.DatasetCheckedAt.Value : at) <= EmergencyFor ? snap.Emergency : false;
    }

    /// <summary>The distributor's page: the default dataset is the default host's region; for another dataset only a host the config names.</summary>
    private static string SiteUrl(DtekConfig config) =>
        string.Equals(config.DatasetUrl, DtekConfig.DefaultDatasetUrl, StringComparison.Ordinal) || !string.Equals(config.Host, DtekConfig.DefaultHost, StringComparison.OrdinalIgnoreCase)
            ? $"https://{config.Host}/ua/shutdowns" : "";

    private static string StateOf(DtekSchedule? schedule, bool old)
    {
        if (schedule is null) return "none";
        return old ? "stale" : "ok";
    }

    /// <summary>The notes on the queues shown and the schedule's age; <paramref name="staleSince"/>: when a stale one was last confirmed, null = fresh.</summary>
    private static void AddScheduleNotes(List<PageNote> notes, DtekConfig config, IReadOnlyList<string> shown, DtekSchedule? schedule, DateTimeOffset? staleSince, TimeZoneInfo tz)
    {
        if (shown.Count == 0) notes.Add(new(PageCodes.DtekQueuesUnknown, "the house's queues are not known: set dtekWatcher.queues (such as GPV1.1)"));
        else if (schedule is null) notes.Add(new(PageCodes.DtekNoSchedule, "no schedule"));
        else if (staleSince is { } at)
        {
            string stamp = Stamp(at, tz), min = config.StaleAfterMin.ToString(CultureInfo.InvariantCulture);
            notes.Add(new(PageCodes.DtekStale, $"stale: last confirmed by the source {stamp}, over {min} min ago", stamp, min));
        }
        if (shown.Count > 1) notes.Add(new(PageCodes.DtekQueueNotFixed, "the queue is not fixed yet: all the house's queues are shown"));
    }

    /// <summary>The notes on the manual queue: refuted by the real cuts, or naming queues that are not the house's.</summary>
    private static void AddManualNotes(List<PageNote> notes, DtekConfig config, DtekSnapshot snap, IReadOnlyList<string> house)
    {
        if (Manual(config) is not { } manual) return;
        if (RefutedBy(config, snap) is { } by) notes.Add(new(PageCodes.DtekGroupRefuted, $"dtekWatcher.group {manual} does not fit the real cuts: two in a row followed {by}", manual, by));
        else if (house.Count > 0 && DtekTime.Members(manual).Where(m => !house.Contains(m, StringComparer.Ordinal)).ToList() is { Count: > 0 } outside)
        {
            string names = string.Join(DtekTime.SetJoin, outside);
            notes.Add(new(PageCodes.DtekGroupNotHouse, $"dtekWatcher.group {names} is not among the house's queues", names));
        }
    }

    /// <summary>The notes on the sources: an unreadable update time, a failed dataset read, a blocked or failed site read.</summary>
    private static void AddSourceNotes(List<PageNote> notes, DtekSnapshot snap, DtekSchedule? schedule, string datasetState, string siteState)
    {
        if (schedule is { UpdateAt: null }) notes.Add(new(PageCodes.DtekUpdateUnreadable, "the distributor's update time cannot be read: the schedule was taken by its collection time"));
        if (string.Equals(snap.DatasetError, "stale", StringComparison.Ordinal) && DtekTime.StaleParts(snap.DatasetDetail) is var (day, update))
            notes.Add(new(PageCodes.DtekDatasetStale, $"the dataset stopped updating: {snap.DatasetDetail}", day, update));
        else if (string.Equals(datasetState, "failed", StringComparison.Ordinal)) notes.Add(new(PageCodes.DtekDatasetFailed, $"dataset read failed ({snap.DatasetError}){(snap.DatasetDetail.Length > 0 ? ": " + snap.DatasetDetail : "")}", snap.DatasetError, snap.DatasetDetail.Length > 0 ? ": " + snap.DatasetDetail : ""));
        if (string.Equals(siteState, "blocked", StringComparison.Ordinal)) notes.Add(new(PageCodes.DtekSiteBlocked, "the site blocks the read"));
        else if (string.Equals(siteState, "failed", StringComparison.Ordinal)) notes.Add(new(PageCodes.DtekSiteFailed, $"site read failed ({snap.SiteError}){(snap.SiteDetail.Length > 0 ? ": " + snap.SiteDetail : "")}", snap.SiteError, snap.SiteDetail.Length > 0 ? ": " + snap.SiteDetail : ""));
    }

    /// <summary>The next planned outage: the first window of <paramref name="q"/> not over yet (one already running starts in the past), when it starts before <paramref name="next"/>.</summary>
    private static NextOutage? Earlier(NextOutage? next, DtekSchedule schedule, string q, List<DtekWindow> planned, DateTimeOffset now, TimeZoneInfo tz)
    {
        int n = planned.FindIndex(w => w.End > now);
        return n >= 0 && (next is null || planned[n].Start < next.Start) ? new NextOutage(planned[n].Start, planned[n].End, q, From(schedule, q, planned[n], tz)) : next;
    }

    /// <summary>The first window of a queue that starts after now, when it starts before <paramref name="at"/>; a running one is skipped.</summary>
    private static DateTimeOffset? Upcoming(DateTimeOffset? at, List<DtekWindow> planned, DateTimeOffset now)
    {
        int n = planned.FindIndex(w => w.Start > now);
        return n >= 0 && (at is null || planned[n].Start < at) ? planned[n].Start : at;
    }

    /// <summary>During a cut: the window the cut belongs to. Queue unknown: the latest return among the house's queues.</summary>
    private static DateTimeOffset? Later(DateTimeOffset? back, List<DtekWindow> planned, bool cut, DateTimeOffset now)
    {
        int r = cut ? planned.FindIndex(w => now >= w.Start - DtekMatcher.Tolerance && now < w.End) : -1;
        return r >= 0 && (back is null || planned[r].End > back) ? planned[r].End : back;
    }

    /// <summary>Today and tomorrow of a queue, with where each planned interval came from (a set's members; a queue alone names itself).</summary>
    private static DtekQueueDays QueueDays(DtekSchedule schedule, string q, List<DtekWindow> planned, DateTime today, TimeZoneInfo tz)
    {
        var from = DtekTime.Resolve(today, tz, true);
        var to = DtekTime.Resolve(today.AddDays(2), tz, false);
        var intervals = planned.Where(w => w.End > from && w.Start < to).Select(w => new DtekInterval(w.Start, w.End, From(schedule, q, w, tz))).ToList();
        return new DtekQueueDays(q, DtekTime.DayText(schedule, q, today, tz), DtekTime.DayText(schedule, q, today.AddDays(1), tz)) { Intervals = intervals };
    }

    /// <summary>
    /// Overdue: no window covers now, and the one the running cut belonged to has ended. The plan no longer gives a return.
    /// Else the planned return is the window's end during a cut.
    /// </summary>
    private static (DateTimeOffset? PlannedReturn, int? OverdueMin) Overdue(DtekSnapshot snap, IReadOnlyList<string> shown, bool cut, DateTimeOffset? back, DateTimeOffset now, TimeZoneInfo tz)
    {
        if (cut && back is null && shown.Count > 0 && snap.OpenCut is { } running
            && Belonged(Plan(snap.Schedule, running.Held, tz), shown, running.Start, now, tz) is { } was && was.End <= now)
            return (was.End, (int)Math.Floor(Math.Min((now - was.End).TotalMinutes, DtekLate.MaxDelta)));
        return (cut ? back : null, null);
    }

    /// <summary>The site's own outage line: only what the site answered during this cut, with its start and end read as times.</summary>
    private static (DtekHouse? House, DateTimeOffset? StartAt, DateTimeOffset? EndAt) SiteOutage(DtekSnapshot snap, bool cut, TimeZoneInfo tz)
    {
        var h = cut && snap.OpenCut is { } open && snap.House is { } answered && answered.FetchedAt >= open.Start ? snap.House : null;
        var outageEndAt = h is { EndText.Length: > 0 } ? DtekParser.ParseDate(h.EndText, tz) : null;
        var outageStartAt = h is { StartText.Length: > 0 } ? DtekParser.ParseDate(h.StartText, tz) : null;
        return (h, outageStartAt, outageEndAt);
    }

    /// <summary>With no planned window for this cut, the end the site gives for the running outage, once it has begun and while it is ahead.</summary>
    private static DateTimeOffset? SiteBack(DateTimeOffset? back, bool cut, DateTimeOffset? outageStartAt, DateTimeOffset? outageEndAt, DateTimeOffset now) =>
        cut && back is null && outageEndAt is { } siteEnd && siteEnd > now && (outageStartAt is null || outageStartAt <= now) ? siteEnd : back;

    /// <summary>Whether the battery lasts until the return: null outside a cut, unknown without an estimate or a return.</summary>
    private static string? Lasts(bool cut, double? hours, DateTimeOffset? back, DateTimeOffset now)
    {
        if (!cut) return null;
        if (hours is { } left && back is { } until) return now.AddHours(left) >= until ? "yes" : "no";
        return "unknown";
    }

    /// <summary>A site time as the page shows it: stamped when it was read, else the site's own text.</summary>
    private static string SiteText(DateTimeOffset? at, string? text, TimeZoneInfo tz) => at is { } t ? Stamp(t, tz) : text ?? "";

    /// <summary>
    /// The state of charge at the return (design.md §11 rule 32): linear from now down to empty over <paramref name="hours"/>, the
    /// estimate that decides <c>batteryLasts</c>; whole percent rounded down, at least 1 when it lasts, 0 when it does not.
    /// </summary>
    public static int? SocAtReturn(string? lasts, double? soc, double? hours, DateTimeOffset? back, DateTimeOffset now)
    {
        if (soc is not { } pct || !double.IsFinite(pct)) return null;
        if (string.Equals(lasts, "no", StringComparison.Ordinal)) return 0;
        if (!string.Equals(lasts, "yes", StringComparison.Ordinal) || hours is not { } left || left <= 0 || back is not { } until) return null;
        double atReturn = Math.Clamp(pct, 0, 100) * (1 - Math.Clamp((until - now).TotalHours / left, 0, 1));
        return Math.Max(1, (int)Math.Floor(atReturn));
    }

    /// <summary>
    /// The planned-off intervals of <paramref name="shown"/> over the history and the schedule in use (its day wins for its
    /// date), ending after now minus 30 days, sorted by start; overlapping and touching intervals are one, their queues joined.
    /// </summary>
    public static IReadOnlyList<DtekInterval> Planned(DtekSnapshot snap, IReadOnlyList<string> shown, DateTimeOffset now, TimeZoneInfo tz)
    {
        ArgumentNullException.ThrowIfNull(snap);
        ArgumentNullException.ThrowIfNull(shown);
        if (shown.Count == 0) return [];
        var byDate = new SortedDictionary<DateTime, DtekDay>();
        foreach (var d in snap.History) byDate[DtekTime.DateOf(d.Start, tz)] = d;
        foreach (var d in snap.Schedule?.Days ?? []) byDate[DtekTime.DateOf(d.Start, tz)] = d;
        if (byDate.Count == 0) return [];
        var all = new DtekSchedule { Days = [.. byDate.Values] };
        var from = now.AddDays(-DtekTime.HistoryDays);
        var found = shown.SelectMany(q => DtekTime.Windows(all, q, DtekSlot.Off, tz).Where(w => w.End > from).Select(w => (Window: w, Queues: From(all, q, w, tz))))
            .OrderBy(x => x.Window.Start).ToList();
        var merged = new List<(DateTimeOffset Start, DateTimeOffset End, List<string> Queues)>();
        foreach (var (w, queues) in found)
        {
            if (merged.Count > 0 && merged[^1].End >= w.Start)
            {
                var last = merged[^1];
                merged[^1] = (last.Start, w.End > last.End ? w.End : last.End, [.. last.Queues.Union(queues, StringComparer.Ordinal)]);
            }
            else merged.Add((w.Start, w.End, [.. queues]));
        }
        return [.. merged.Select(m => new DtekInterval(m.Start, m.End, m.Queues))];
    }

    private static double? Bounded(double? h) => h is { } raw && double.IsFinite(raw) && raw >= 0 ? Math.Min(raw, MaxHours) : null;

    /// <summary>The battery estimate's bound, hours.</summary>
    public const double MaxHours = 24 * 30;

    /// <summary>Recorded cuts below which no usual lateness is given.</summary>
    public const int MinLate = 3;

    /// <summary>The median end delta, whole minutes (a half rounds away from zero); null under <see cref="MinLate"/> cuts.</summary>
    public static int? Median(IReadOnlyList<DtekLate> late)
    {
        if (late.Count < MinLate) return null;
        int[] d = [.. late.Select(e => e.EndDelta).Order()];
        int m = d.Length / 2;
        return d.Length % 2 == 1 ? d[m] : (int)Math.Round((d[m - 1] + (double)d[m]) / 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// The plan a running or finished cut is read against: the schedule in use, with the days it no longer has (a cut that
    /// began before midnight) taken from the schedule held when the cut began.
    /// </summary>
    public static DtekSchedule? Plan(DtekSchedule? current, DtekSchedule? held, TimeZoneInfo tz)
    {
        if (held is null || current is null) return current ?? held;
        var days = current.Days.ToList();
        days.AddRange(held.Days.Where(d => !current.Days.Exists(c => DtekTime.DateOf(c.Start, tz) == DtekTime.DateOf(d.Start, tz))));
        days.Sort((a, b) => a.Start.CompareTo(b.Start));
        return new DtekSchedule { Days = days };
    }

    /// <summary>
    /// The planned window a cut belongs to, seen at <paramref name="until"/> (its end, or now while it runs): the first
    /// window of a queue that holds the cut's start (from 20 minutes before the window), stretched over the windows of
    /// that queue that begin, less 20 minutes, by <paramref name="until"/>. Among the queues, the one with the latest end.
    /// Null when the cut began in no planned window.
    /// </summary>
    public static (string Queue, DateTimeOffset Start, DateTimeOffset End)? Belonged(DtekSchedule? plan, IReadOnlyList<string> queues, DateTimeOffset start, DateTimeOffset until, TimeZoneInfo tz)
    {
        if (plan is null) return null;
        (string, DateTimeOffset, DateTimeOffset)? best = null;
        foreach (var q in queues)
        {
            var planned = DtekTime.Windows(plan, q, DtekSlot.Off, tz);
            int first = planned.FindIndex(w => start >= w.Start - DtekMatcher.Tolerance && start < w.End);
            if (first < 0) continue;
            var end = planned[first].End;
            for (int k = first + 1; k < planned.Count && planned[k].Start - DtekMatcher.Tolerance <= until; k++) end = planned[k].End;
            if (best is null || end > best.Value.Item3) best = (q, planned[first].Start, end);
        }
        return best;
    }

    private static int Minutes(TimeSpan t) => (int)Math.Round(Math.Clamp(t.TotalMinutes, -DtekLate.MaxDelta, DtekLate.MaxDelta), MidpointRounding.AwayFromZero);

    /// <summary>
    /// A finished cut's lateness (design.md §11 rule 25): against the window it belonged to in the plan as it stood at its end, and
    /// the window it belonged to in the schedule held at its start; null when it began in no planned window then, or when it
    /// lasted less than <paramref name="minCut"/> (design.md §11 rule 29).
    /// </summary>
    public static DtekLate? Lateness(DtekCut seen, DtekSchedule? current, DtekSchedule? held, IReadOnlyList<string> queues, TimeZoneInfo tz, TimeSpan minCut)
    {
        if (seen.End - seen.Start < minCut) return null;
        if (Belonged(Plan(current, held, tz), queues, seen.Start, seen.End, tz) is not { } end) return null;
        var first = Belonged(held, queues, seen.Start, seen.End, tz);
        return new DtekLate
        {
            Start = seen.Start, End = seen.End, Queue = end.Queue, Date = Day(TimeZoneInfo.ConvertTime(end.Start, tz).Date),
            StartDelta = Minutes(seen.Start - end.Start), EndDelta = Minutes(seen.End - end.End),
            FirstStartDelta = first is { } f ? Minutes(seen.Start - f.Start) : null, FirstEndDelta = first is { } g ? Minutes(seen.End - g.End) : null,
            Union = DtekTime.Members(end.Queue).Count > 1,
        };
    }

    /// <summary>
    /// What moved for the shown queues between two schedules, on the days both have: "GPV1.1 07.10.2026: 17:00-21:00 ->
    /// 16:00-21:00", joined; "" when nothing did.
    /// </summary>
    public static string Changes(DtekSchedule? before, DtekSchedule after, IReadOnlyList<string> shown, TimeZoneInfo tz) =>
        string.Join("; ", Moved(before, after, shown, tz).Select(m => m.Text));

    /// <summary>
    /// The same, one entry per queue and day (the key names both). Compared are the parsed planned-off half hours, never
    /// the texts or the order a source wrote them in: a "possible" or unknown cell changing is no moved plan.
    /// </summary>
    public static List<(string Key, string Text)> Moved(DtekSchedule? before, DtekSchedule after, IReadOnlyList<string> shown, TimeZoneInfo tz)
    {
        var moved = new List<(string, string)>();
        if (before is null) return moved;
        foreach (var day in after.Days)
        {
            var date = DtekTime.DateOf(day.Start, tz);
            var old = before.Days.Find(d => DtekTime.DateOf(d.Start, tz) == date);
            if (old is null) continue;
            foreach (var q in shown)
            {
                if (DtekTime.Slots(old, q) is not { } was || DtekTime.Slots(day, q) is not { } now || DtekTime.OffMask(was) == DtekTime.OffMask(now)) continue;
                moved.Add(($"{q} {Day(date)}", $"{q} {Day(date)}: {DtekTime.DayText(before, q, date, tz)} -> {DtekTime.DayText(after, q, date, tz)}"));
            }
        }
        return moved;
    }

    /// <summary>The planned-off half hours of the queues are the same on every day both schedules have.</summary>
    public static bool SameWindows(DtekSchedule a, DtekSchedule b, IReadOnlyList<string> queues, TimeZoneInfo tz) => Moved(a, b, queues, tz).Count == 0;
}
