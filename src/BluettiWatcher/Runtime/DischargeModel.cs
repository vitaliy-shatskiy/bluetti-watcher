using BluettiWatcher.Storage;

namespace BluettiWatcher.Runtime;

/// <summary>
/// Battery-time pieces fitted from the station's own history (design.md §7 Battery time): the cuts, the clean discharge
/// stretches, the loss model over them shrunk toward the configured efficiency, and a
/// replay that scores a forecast against what the SOC really did. Pure functions over history rows, no I/O.
/// </summary>
internal static class DischargeModel
{
    /// <summary>The prior's weight, in hours of clean discharge: the fit moves off the configured efficiency as data outweighs it.</summary>
    public const double PriorHours = 2;

    /// <summary>A silence longer than this splits a cut: the readings after it cannot be told from a new cut.</summary>
    public const long SplitGapSec = 3 * 3600;

    /// <summary>The scored horizons, minutes.</summary>
    public static readonly int[] Horizons = [30, 60, 120];

    /// <summary>The first minutes of a cut, scored apart: the load settles (eco mode) and little is measured yet.</summary>
    public const int EarlyMin = 30;

    /// <summary>The first reading from this many seconds before the horizon to <see cref="TargetLateSec"/> after it stands for it.</summary>
    public const long TargetEarlySec = 30;

    /// <summary>See <see cref="TargetEarlySec"/>: a missed poll moves the target up to this much later.</summary>
    public const long TargetLateSec = 90;

    private static bool Off(HistoryRow r) => r.Mains < 0.5 && r.Soc is { } s && double.IsFinite(s);

    private static double Load(HistoryRow r) => Math.Max(0, (r.OutAc ?? 0) + (r.OutDc ?? 0));

    /// <summary>
    /// The cuts in time-ordered rows: runs of readings off mains with a SOC, as the service counts a cut. Mains ends a run
    /// only once its readings span <c>mainsBackSec</c> (the service keeps the cut, and eco, through a shorter return), so
    /// a flicker's readings lie inside a cut and every reader of a cut skips rows on mains. A row without a SOC is skipped.
    /// A silence over <see cref="SplitGapSec"/>, the clock stepping back, or a SOC rise across a silence over
    /// <c>maxGapSec</c> starts a new run: the rise proves mains came back long enough to charge, so the service lifted eco
    /// and the next cut brings its own.
    /// </summary>
    public static List<Cut> Cuts(IReadOnlyList<HistoryRow> rows, StationConfig c)
    {
        var cuts = new List<Cut>();
        int start = -1, last = -1;
        long mainsFrom = -1;   // the first reading of the mains run since the cut's last reading off mains
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.Mains >= 0.5)
            {
                if (start >= 0 && MainsEndsCut(r, ref mainsFrom, c))
                {
                    cuts.Add(new(start, last));
                    start = -1;
                }
                continue;
            }
            if (!Off(r)) continue;
            mainsFrom = -1;
            if (start >= 0 && SplitsCut(rows[last], r, c))
            {
                cuts.Add(new(start, last));
                start = -1;
            }
            if (start < 0) start = i;
            last = i;
        }
        if (start >= 0) cuts.Add(new(start, last));
        return cuts;
    }

    /// <summary>A reading on mains inside a cut: the mains run starts at its first reading and ends the cut once it spans <c>mainsBackSec</c>.</summary>
    private static bool MainsEndsCut(HistoryRow r, ref long mainsFrom, StationConfig c)
    {
        if (mainsFrom < 0) mainsFrom = r.At;
        return r.At - mainsFrom >= c.MainsBackSec;
    }

    /// <summary>The reading <paramref name="r"/> off mains after <paramref name="p"/> starts a new cut (see <see cref="Cuts"/>).</summary>
    private static bool SplitsCut(HistoryRow p, HistoryRow r, StationConfig c)
    {
        long gap = r.At - p.At;
        return gap <= 0 || gap > SplitGapSec || (gap > c.MaxGapSec && r.Soc > p.Soc);
    }

    /// <summary>
    /// The clean stretches of a cut: from one SOC step down to a later one, at least <c>RateMinDrop</c> points over
    /// <c>RateMinSpanMin</c> minutes, closed at the first step that satisfies both. A gap over <c>maxGapSec</c>, DC input,
    /// a SOC rise or a single step over <c>socJumpFloor</c> points drops the stretch in progress; the next step starts one.
    /// The output energy counts each reading's load until the next reading.
    /// </summary>
    public static void Stretches(IReadOnlyList<HistoryRow> rows, Cut cut, StationConfig c, List<Stretch> into)
    {
        int from = -1;   // the row of the step the stretch starts at
        double wh = 0;
        for (int i = cut.Start + 1; i <= cut.End; i++)
        {
            var p = rows[i - 1];
            var r = rows[i];
            if (!Off(r)) continue;
            if (!Off(p)) { from = -1; continue; }
            double step = p.Soc!.Value - r.Soc!.Value;
            long dt = r.At - p.At;
            if (BreaksStretch(p, r, step, dt, c))
            {
                from = -1;
                continue;
            }
            if (from >= 0) wh += Load(p) * dt / 3600.0;
            if (step <= 0) continue;
            if (from < 0) { from = i; wh = 0; continue; }
            double drop = rows[from].Soc!.Value - r.Soc.Value;
            long span = r.At - rows[from].At;
            if (ClosesStretch(drop, span, c))
            {
                into.Add(new(drop, span / 3600.0, wh));
                from = i;
                wh = 0;
            }
        }
    }

    /// <summary>A step that drops the stretch in progress: a gap, DC input, a SOC rise or a jump (see <see cref="Stretches"/>).</summary>
    private static bool BreaksStretch(HistoryRow p, HistoryRow r, double step, long dt, StationConfig c) =>
        dt <= 0 || dt > c.MaxGapSec || r.InDc > 0 || p.InDc > 0 || step < 0 || step > c.SocJumpFloor;

    /// <summary>A stretch is closed at the first step that has dropped <c>RateMinDrop</c> points over <c>RateMinSpanMin</c> minutes.</summary>
    private static bool ClosesStretch(double drop, long span, StationConfig c) =>
        drop >= c.RateMinDrop && span >= c.RateMinSpanMin * 60L;

    /// <summary>The prior: no idle draw, the configured efficiency for every load.</summary>
    public static LossFit Prior(StationConfig c) =>
        new(0, 100.0 / (c.CapacityWh * Math.Clamp(c.Efficiency, RuntimeEstimator.LearnedMin, 1)), 0);

    /// <summary>
    /// The loss model by least squares over the stretches (drop = Idle x hours + PerWh x Wh), shrunk toward the prior: the
    /// prior enters as <paramref name="priorHours"/> of discharge at half and at one and a half times the mean load, cut
    /// into pieces as long as the mean clean stretch (a stretch of h hours weighs h squared in the sums, so only pieces of
    /// the data's own length make the prior weigh as many hours of discharge as it is given), so with
    /// little data the fit stays near the configured efficiency and with much data the data decide. Idle below 0 refits with
    /// Idle = 0 (the bounded least squares). A fit outside the physical bounds (k below 0 or from 1) is rejected: the prior.
    /// </summary>
    public static LossFit Fit(IReadOnlyList<Stretch> stretches, StationConfig c, double priorHours = PriorHours)
    {
        var prior = Prior(c);
        double hours = 0, wh = 0;
        foreach (var s in stretches.Where(Usable))
        {
            hours += s.Hours;
            wh += s.OutWh;
        }
        if (!(hours > 0) || !(wh > 0)) return prior;
        double mean = wh / hours;
        double shh = 0, she = 0, see = 0, shy = 0, sey = 0;
        int count = 0;
        void Add(double h, double e, double y, double pieces = 1)
        {
            shh += pieces * h * h;
            she += pieces * h * e;
            see += pieces * e * e;
            shy += pieces * h * y;
            sey += pieces * e * y;
        }
        foreach (var s in stretches.Where(Usable))
        {
            Add(s.Hours, s.OutWh, s.Drop);
            count++;
        }
        if (priorHours > 0)
        {
            double h = hours / count;   // the mean clean stretch
            foreach (double f in (double[])[0.5, 1.5]) Add(h, f * mean * h, prior.Drain(f * mean) * h, priorHours / 2 / h);
        }
        var (idle, perWh) = Solve(shh, she, see, shy, sey);
        var fit = new LossFit(idle, perWh, hours);
        return Physical(fit, c) ? fit : prior;
    }

    private static bool Usable(Stretch s) => s.Hours > 0 && double.IsFinite(s.Drop) && double.IsFinite(s.OutWh);

    /// <summary>The least squares from the sums; Idle below 0 (or no solution) = Idle 0 and PerWh alone.</summary>
    private static (double Idle, double PerWh) Solve(double shh, double she, double see, double shy, double sey)
    {
        double det = shh * see - she * she;
        double idle, perWh;
        if (det > 1e-9 * shh * see)
        {
            idle = (see * shy - she * sey) / det;
            perWh = (shh * sey - she * shy) / det;
        }
        else (idle, perWh) = (-1, 0);
        if (!(idle >= 0)) (idle, perWh) = (0, see > 0 ? sey / see : double.NaN);
        return (idle, perWh);
    }

    /// <summary>The physical bounds: no negative idle draw, 0 &lt;= k &lt; 1 at the configured capacity.</summary>
    public static bool Physical(LossFit f, StationConfig c) =>
        double.IsFinite(f.Idle) && f.Idle >= 0 && double.IsFinite(f.K(c)) && f.K(c) >= 0 && f.K(c) < 1;

    /// <summary>The eco profile's prior weight, in cuts: one or two eco cuts move the ratio and the share only part of the way.</summary>
    public const double EcoPriorCuts = 2;

    /// <summary>The load after eco on is averaged over this long.</summary>
    public const long EcoRatioWindowSec = 900;

    /// <summary>An eco-on this long before a cut's first reading still belongs to the cut (the switch can beat the reading).</summary>
    public const long EcoLeadSec = 60;

    /// <summary>The first eco-on in the cut (sorted times), or null.</summary>
    public static long? EcoIn(IReadOnlyList<HistoryRow> rows, Cut cut, IReadOnlyList<long> eco)
    {
        long from = rows[cut.Start].At - EcoLeadSec, to = rows[cut.End].At;
        foreach (long e in eco)
            if (e >= from && e <= to) return e;
        return null;
    }

    /// <summary>
    /// The eco profile of the cuts (all but <paramref name="skip"/>): per cut with an eco-on, the delay from its first
    /// reading and the mean load in <see cref="EcoRatioWindowSec"/> after over the mean load before. The ratio is the
    /// geometric mean shrunk toward 1 and the share is the eco cuts over the cuts long enough to have seen it, both with
    /// <see cref="EcoPriorCuts"/> of prior weight. The latest delay is capped at <paramref name="maxDelayCapSec"/> (the
    /// service sees a cut's start only that far back). No eco cut, or a profile out of bounds: <see cref="EcoProfile.None"/>.
    /// </summary>
    public static EcoProfile Eco(IReadOnlyList<HistoryRow> rows, IReadOnlyList<Cut> cuts, IReadOnlyList<long> eco, long maxDelayCapSec, int skip = -1)
    {
        var delays = new List<double>();
        var plainLengths = new List<long>();
        double logSum = 0;
        int ratios = 0;
        for (int k = 0; k < cuts.Count; k++)
        {
            if (k == skip) continue;
            var cut = cuts[k];
            long start = rows[cut.Start].At;
            if (EcoIn(rows, cut, eco) is not { } e)
            {
                plainLengths.Add(rows[cut.End].At - start);
                continue;
            }
            delays.Add(Math.Max(0, e - start));
            if (LoadRatio(rows, cut, e) is { } ratio)
            {
                logSum += Math.Log(ratio);
                ratios++;
            }
        }
        if (delays.Count == 0) return EcoProfile.None;
        delays.Sort();
        long delay = (long)Quantile(delays, 0.5), maxDelay = Math.Min((long)delays[^1], maxDelayCapSec);
        int eligible = delays.Count + plainLengths.Count(l => l >= delay);
        var profile = new EcoProfile(Math.Exp(logSum / (ratios + EcoPriorCuts)), delays.Count / (eligible + EcoPriorCuts), delay, maxDelay);
        return profile.Sound ? profile : EcoProfile.None;
    }

    /// <summary>The cut's mean load in <see cref="EcoRatioWindowSec"/> after eco on <paramref name="e"/> over the mean load before; null without both.</summary>
    private static double? LoadRatio(IReadOnlyList<HistoryRow> rows, Cut cut, long e)
    {
        double pre = 0, post = 0;
        int nPre = 0, nPost = 0;
        for (int i = cut.Start; i <= cut.End; i++)
        {
            if (!Off(rows[i])) continue;
            if (rows[i].At < e) { pre += Load(rows[i]); nPre++; }
            else if (rows[i].At > e && rows[i].At <= e + EcoRatioWindowSec) { post += Load(rows[i]); nPost++; }
        }
        return nPre > 0 && nPost > 0 && pre > 0 && post > 0 ? post / nPost / (pre / nPre) : null;
    }

    /// <summary>
    /// The first reading of the cut the trailing <paramref name="rows"/> end in, or null: the last row is not off mains, or
    /// the cut reaches back to the first row read (it began before the rows: its start is not known).
    /// </summary>
    public static long? CutStartAt(IReadOnlyList<HistoryRow> rows, StationConfig c)
    {
        var cuts = Cuts(rows, c);
        return cuts.Count > 0 && cuts[^1] is var last && last.End == rows.Count - 1 && last.Start > 0 ? rows[last.Start].At : null;
    }

    /// <summary>When eco is due in this cut, or null: not seen yet, a share above 0, and the cut not past the latest delay.</summary>
    private static long? EcoDue(EcoProfile eco, long at, CutState? cut) =>
        cut is { EcoSeen: false } s && eco.Share > 0 && at - s.StartAt <= eco.MaxDelaySec ? Math.Max(at, s.StartAt + eco.DelaySec) : null;

    /// <summary>
    /// The SOC points the battery drops over the next <paramref name="hours"/> from <paramref name="at"/>: the drain at the
    /// load, and from the time eco is due the drain at the load times the eco factor.
    /// </summary>
    public static double Drop(LossFit fit, EcoProfile eco, double load, long at, CutState? cut, double hours)
    {
        double d1 = fit.Drain(load);
        if (EcoDue(eco, at, cut) is not { } due) return d1 * hours;
        double before = Math.Min(hours, (due - at) / 3600.0);
        return d1 * before + fit.Drain(load * eco.Factor) * (hours - before);
    }

    /// <summary>The hours until the battery has dropped <paramref name="points"/>, by <see cref="Drop"/>'s two drains; infinity when it never does.</summary>
    public static double HoursFor(LossFit fit, EcoProfile eco, double load, long at, CutState? cut, double points)
    {
        if (!(points > 0)) return 0;
        double d1 = fit.Drain(load);
        double before = EcoDue(eco, at, cut) is { } due ? (due - at) / 3600.0 : double.PositiveInfinity;
        if (d1 * before >= points) return d1 > 0 ? points / d1 : double.PositiveInfinity;
        double d2 = fit.Drain(load * eco.Factor);
        return d2 > 0 ? before + (points - d1 * before) / d2 : double.PositiveInfinity;
    }

    /// <summary>The fewest held-out residuals an interval is read from.</summary>
    public const int MinResiduals = 30;

    /// <summary>The fewest cuts those residuals come from: a minute's residual is close to the next one, a cut is the independent unit.</summary>
    public const int MinCuts = 5;

    /// <summary>
    /// The model from the history: the loss fit over every clean stretch, and the interval from leave-one-cut-out residuals
    /// (each cut forecast at its current load by the fit without it; real drain minus forecast, points an hour) at 120
    /// minutes, else 60, else 30, with at least <see cref="MinResiduals"/> of them from <see cref="MinCuts"/> cuts. One pass
    /// over the rows plus one replay; run on a refit, never on each poll. <paramref name="eco"/>: the eco-on times, sorted
    /// (none = no eco profile, the loss model alone); the forecasts the range is read from use the eco profile too.
    /// </summary>
    public static FittedRuntime Learn(IReadOnlyList<HistoryRow> rows, StationConfig c, long nowSec, IReadOnlyList<long>? eco = null)
    {
        eco ??= [];
        long ecoCap = c.RateWindowMin * 60L;
        var cuts = Cuts(rows, c);
        var per = new List<Stretch>[cuts.Count];
        var all = new List<Stretch>();
        for (int k = 0; k < cuts.Count; k++)
        {
            per[k] = [];
            Stretches(rows, cuts[k], c, per[k]);
            all.AddRange(per[k]);
        }
        var fit = Fit(all, c);
        EcoProfile? ecoAll = Eco(rows, cuts, eco, ecoCap) is var p && p != EcoProfile.None ? p : null;   // no eco: stored as before
        var ecoAt = cuts.Select(k => EcoIn(rows, k, eco)).ToArray();
        var errors = Horizons.ToDictionary(h => h, _ => new List<double>());
        var cutsSeen = Horizons.ToDictionary(h => h, _ => 0);
        for (int k = 0; k < cuts.Count; k++)
        {
            var others = new List<Stretch>(all.Count);
            for (int j = 0; j < cuts.Count; j++) if (j != k) others.AddRange(per[j]);
            var held = Fit(others, c);
            var heldEco = Eco(rows, cuts, eco, ecoCap, skip: k);
            var cut = cuts[k];
            long? seen = ecoAt[k];
            var before = Horizons.ToDictionary(h => h, h => errors[h].Count);
            // the error is predicted minus real SOC: a positive one = the real drop was larger = the real drain faster
            Replay(rows, [cut], (i, _, h) => Drop(held, heldEco, Load(rows[i]), rows[i].At, new CutState(rows[cut.Start].At, seen <= rows[i].At), h / 60.0) / (h / 60.0),
                r => errors[r.Horizon].Add(r.Error * 60 / r.Horizon));
            foreach (int h in Horizons) if (errors[h].Count > before[h]) cutsSeen[h]++;
        }
        var band = Interval(errors, cutsSeen);
        return new(fit, band?.Lo, band?.Hi, nowSec, ecoAll);
    }

    /// <summary>The 10 % and 90 % residuals at the longest horizon with enough of them from enough cuts; null when none has.</summary>
    private static (double Lo, double Hi)? Interval(Dictionary<int, List<double>> errors, Dictionary<int, int> cutsSeen)
    {
        for (int h = Horizons.Length - 1; h >= 0; h--)
        {
            var e = errors[Horizons[h]];
            if (e.Count < MinResiduals || cutsSeen[Horizons[h]] < MinCuts) continue;
            e.Sort();
            return (Quantile(e, 0.1), Quantile(e, 0.9));
        }
        return null;
    }

    /// <summary>The <paramref name="q"/> quantile of sorted values, linear between neighbours.</summary>
    public static double Quantile(List<double> sorted, double q)
    {
        double pos = q * (sorted.Count - 1);
        int lo = (int)Math.Floor(pos);
        int hi = Math.Min(sorted.Count - 1, lo + 1);
        return sorted[lo] + (pos - lo) * (sorted[hi] - sorted[lo]);
    }

    /// <summary>
    /// Replays the cuts: at each reading off mains, the forecast drain (SOC points an hour over the next h minutes, from
    /// <paramref name="drain"/>, which must read only rows up to the index it gets) against the real SOC h minutes later
    /// in the same cut, for each of <see cref="Horizons"/>. A forecast is never below 0 %. No target near the horizon = not
    /// scored, nor a forecast whose horizon spans a reading on mains (a flicker) or a SOC rise: the battery charged in
    /// between and the real SOC says nothing about the forecast drain.
    /// </summary>
    public static void Replay(IReadOnlyList<HistoryRow> rows, IReadOnlyList<Cut> cuts, Func<int, Cut, int, double?> drain, Action<Residual> sink)
    {
        for (int ci = 0; ci < cuts.Count; ci++)
        {
            var cut = cuts[ci];
            var breaks = Breaks(rows, cut);
            foreach (int h in Horizons) ReplayHorizon(rows, cut, ci, h, breaks, drain, sink);
        }
    }

    /// <summary>breaks[k]: the readings on mains and the SOC rises from the cut's start up to row k.</summary>
    private static int[] Breaks(IReadOnlyList<HistoryRow> rows, Cut cut)
    {
        var breaks = new int[cut.End - cut.Start + 1];
        double? prev = null;
        for (int k = cut.Start, n = 0; k <= cut.End; k++)
        {
            if (!Off(rows[k])) { if (rows[k].Mains >= 0.5) n++; }
            else
            {
                if (rows[k].Soc > prev) n++;
                prev = rows[k].Soc;
            }
            breaks[k - cut.Start] = n;
        }
        return breaks;
    }

    /// <summary>One horizon of <see cref="Replay"/> over cut <paramref name="ci"/>.</summary>
    private static void ReplayHorizon(IReadOnlyList<HistoryRow> rows, Cut cut, int ci, int h, int[] breaks, Func<int, Cut, int, double?> drain, Action<Residual> sink)
    {
        long t0 = rows[cut.Start].At;
        int j = cut.Start;
        for (int i = cut.Start; i <= cut.End; i++)
        {
            if (!Off(rows[i])) continue;
            long want = rows[i].At + h * 60L;
            j = Math.Max(j, i);
            while (j < cut.End && rows[j].At < want - TargetEarlySec) j++;
            if (rows[j].At < want - TargetEarlySec) break;   // the cut ends before the horizon
            if (rows[j].At > want + TargetLateSec || !Off(rows[j]) || breaks[j - cut.Start] != breaks[i - cut.Start]) continue;
            if (drain(i, cut, h) is not { } d || !double.IsFinite(d)) continue;
            double predicted = Math.Max(0, rows[i].Soc!.Value - d * h / 60.0);
            sink(new(ci, h, rows[i].At - t0 < EarlyMin * 60L, predicted - rows[j].Soc!.Value));
        }
    }
}
