using System.Globalization;
using System.Text.RegularExpressions;

namespace BluettiWatcher.PowerMode;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed partial class PowerModeSwitch
{
    private const int DefaultEcoMinutes = 240;

    [GeneratedRegex(@"^(?<hour>\d{1,2}):(?<minute>\d{2})$", RegexOptions.CultureInvariant, RegexTimeout.MatchTimeoutMs)]
    private static partial Regex ClockPattern();

    [GeneratedRegex(@"^\d{1,4}$", RegexOptions.CultureInvariant, RegexTimeout.MatchTimeoutMs)]
    private static partial Regex MinutesPattern();

    /// <summary>`HH:mm` local wall clock (the PC's zone) -> the next such instant; `24:00` = the coming midnight. null = not a time.</summary>
    private DateTimeOffset? ResolveUntil(string text)
    {
        var m = ClockPattern().Match(text);
        if (!m.Success || !int.TryParse(m.Groups["hour"].Value, NumberStyles.None, Inv, out int h) || !int.TryParse(m.Groups["minute"].Value, NumberStyles.None, Inv, out int mi)) return null;
        if (mi > 59 || h > 24 || (h == 24 && mi != 0)) return null;
        var zone = Zone();
        var now = TimeZoneInfo.ConvertTime(Now, zone);
        var today = h == 24 ? now.Date.AddDays(1) : now.Date.AddHours(h).AddMinutes(mi);
        return new[] { today, today.AddDays(1) }.SelectMany(wall => Instants(wall, zone)).First(at => at > now);
    }

    /// <summary>The instants a wall-clock time names, in order: two in the hour the autumn clock change repeats.</summary>
    private static IEnumerable<DateTimeOffset> Instants(DateTime wall, TimeZoneInfo zone) => zone.IsAmbiguousTime(wall)
        ? zone.GetAmbiguousTimeOffsets(wall).OrderDescending().Select(offset => new DateTimeOffset(wall, offset))
        : [new DateTimeOffset(wall, zone.GetUtcOffset(wall))];

    private int Eco(string path, PmArgs a, PmConfig cfg)
    {
        var notes = new List<string>(cfg.Warn);
        bool station = string.Equals(a.Source, StationSource, StringComparison.Ordinal);
        bool activate, keep;
        string prev, ret, keptPlan;
        PmFlag written;
        try
        {
            if (EcoEndTime(a, station, out var untilAt) is { } code) return code;
            var flag = ReadFlag(path);
            if (flag is not null && string.Equals(flag.Mode, "emergency", StringComparison.Ordinal)) { Say($"{StatusLine(flag)} (eco not set: emergency is stricter; run off first)"); return 2; }
            // The station never replaces an eco that is on: a manual one keeps its end time, its own keeps its since. It only
            // applies what that eco left unapplied (a plan or a GPU cap whose step failed), so the page's Eco repairs it.
            keep = station && flag is not null && string.Equals(flag.Mode, "eco", StringComparison.Ordinal);
            // A plan already recorded (eco on, or ended and not restored yet) stays the plan to return to.
            keptPlan = flag?.PrevPlan ?? "";
            (prev, activate, ret) = EcoPlan(keptPlan, keep, cfg, notes);
            var gpu = EcoGpuCap(flag, keep, cfg, notes);
            var ecoFlag = keep
                ? new PmWrite
                {
                    Mode = "eco", Since = flag!.RawSince, Until = flag.Until, UntilAt = flag.UntilAt, Source = flag.Source, By = flag.By,
                    Replaced = flag.Replaced, PrevPlan = prev, Battery = flag.Battery, PrevGpuLimitW = gpu.Prev, GpuCapW = gpu.Cap,
                }
                : new PmWrite { Mode = "eco", UntilAt = untilAt, Source = a.Source, PrevPlan = prev, Battery = flag?.Battery, PrevGpuLimitW = gpu.Prev, GpuCapW = gpu.Cap };
            // A kept eco with nothing to repair is not rewritten. A debt goes into the flag before its setting changes.
            written = keep && string.Equals(prev, flag!.PrevPlan, StringComparison.Ordinal) && gpu.Set is null ? flag : WriteFlag(path, ecoFlag);
            if (gpu.Set is { } cap) written = ApplyEcoGpuCap(path, cap, gpu.Prev, ecoFlag, written, notes);
        }
        catch (Exception e) when (Fails(e)) { Say($"power mode: COULD NOT RUN: {e.Message}"); return 2; }
        if (activate) ActivatePowerSaver(ret, notes);
        if (EcoEndTask(path, keep, station, prev, keptPlan, ret, written) is { } note) notes.Add(note);
        SayAll(StatusLines(written, keep ? " (already on, kept)" : ""));
        SayAll(notes);
        return 0;
    }

    /// <summary>-Until / -For checked and turned into the end time (none for the station's eco) · null = valid, else the exit code.</summary>
    private int? EcoEndTime(PmArgs a, bool station, out DateTimeOffset? untilAt)
    {
        untilAt = null;
        if (station && (a.Until.Length > 0 || a.For.Length > 0)) { Say("power mode: COULD NOT RUN: an eco from the station has no end time (-Until / -For)"); return 2; }
        if (a.Until.Length > 0 && a.For.Length > 0) { Say("power mode: COULD NOT RUN: pass -Until or -For, not both"); return 2; }
        if (a.Until.Length > 0)
        {
            untilAt = ResolveUntil(a.Until);
            if (untilAt is null) { Say($"power mode: COULD NOT RUN: -Until '{a.Until}' is not HH:mm"); return 2; }
        }
        else if (!station)
        {
            int minutes = DefaultEcoMinutes;
            if (a.For.Length > 0 && (!RegexTimeout.Matches(MinutesPattern(), a.For) || !int.TryParse(a.For, NumberStyles.None, Inv, out minutes) || minutes < 1 || minutes > 1440))
            { Say($"power mode: COULD NOT RUN: -For '{a.For}' is not minutes 1-1440"); return 2; }
            untilAt = Now.AddMinutes(minutes);
        }
        return null;
    }

    /// <summary>
    /// The plan eco returns to (<paramref name="recorded"/> when one is), whether Power saver is to be switched on, and the plan
    /// the end sets.
    /// </summary>
    private (string Prev, bool Activate, string Ret) EcoPlan(string recorded, bool keep, PmConfig cfg, List<string> notes)
    {
        string prev = recorded;
        bool activate = false;
        // A kept eco that owes a plan: Power saver is set again when it is not the active plan (its switch failed or
        // something switched it off); the plan recorded stays the plan to return to.
        bool planOwed = keep && prev.Length > 0;
        var plans = Plans();
        if (plans is null) notes.Add("warn: powercfg did not list the power plans: the power plan is unchanged");
        else if (!plans.All.Contains(SaverPlan, StringComparer.Ordinal)) notes.Add($"warn: the Power saver plan ({SaverPlan}) is not on this machine: the power plan is unchanged");
        else if (string.Equals(plans.Active, SaverPlan, StringComparison.Ordinal))
        {
            // Power saver is never recorded: switched on by hand before eco, the plan off returns to is recorded instead.
            if (prev.Length == 0)
            {
                prev = ResolveReturnPlan("", cfg, plans).Target;
                notes.Add($"plan: Power saver was already on; returns to {prev}");
            }
            else if (!planOwed) notes.Add($"plan: Power saver stays on; returns to {ResolveReturnPlan(prev, cfg, plans).Target}");
        }
        else if (prev.Length == 0 && plans.Active.Length == 0) notes.Add("warn: the active power plan could not be read: the power plan is unchanged");
        else
        {
            if (prev.Length == 0) prev = plans.Active;
            activate = true;
        }
        string ret = prev.Length > 0 ? ResolveReturnPlan(prev, cfg, plans).Target : "";
        return (prev, activate, ret);
    }

    /// <summary>
    /// The GPU power cap: the limit in force goes into the flag before the minimum is set, so a crash in between leaves a debt
    /// `off` pays. A limit already recorded (eco is on) stays. (limit to return to, cap, the cap to set now · null = none).
    /// </summary>
    private (double? Prev, double? Cap, double? Set) EcoGpuCap(PmFlag? flag, bool keep, PmConfig cfg, List<string> notes)
    {
        double? gpuPrev = flag?.PrevGpuLimitW, gpuCapW = flag?.GpuCapW;
        if (Truthy(gpuPrev))
        {
            if (!keep) notes.Add($"gpu cap: stays on (returns to {Watts(gpuPrev!.Value)} W)");
            GpuRecap(flag!, cfg, notes);
            return (gpuPrev, gpuCapW, null);
        }
        if (!cfg.GpuCap || !GpuSeam) return (gpuPrev, gpuCapW, null);
        var q = GpuLimits();
        if (q.Error.Length > 0)
        {
            notes.Add($"note: gpu cap not set ({q.Error})");
            return (gpuPrev, gpuCapW, null);
        }
        if (q.Limit <= q.Min)
        {
            notes.Add($"gpu cap: the power limit is already the minimum ({Watts(q.Min)} W)");
            return (gpuPrev, gpuCapW, null);
        }
        return (q.Limit, q.Min, q.Min);
    }

    /// <summary>The cap set after the flag that owes it is written; the flag follows what the set did · the flag as written.</summary>
    private PmFlag ApplyEcoGpuCap(string path, double cap, double? gpuPrev, PmWrite ecoFlag, PmFlag written, List<string> notes)
    {
        var r = SetGpuLimit(cap, "cap");
        ecoFlag.Since = written.Since;
        ecoFlag.Until = written.Until;
        if (r.Reached)
        {
            double applied = r.Applied ?? cap;
            notes.Add($"gpu cap: {Watts(applied)} W (returns to {Watts(gpuPrev!.Value)} W)");
            // The cap task sets its own fixed value: that is the cap in force.
            if (Math.Abs(applied - cap) >= 0.5) { ecoFlag.GpuCapW = applied; return WriteFlag(path, ecoFlag); }
            return written;
        }
        if (r.TimedOut)
        {
            notes.Add($"note: gpu cap not confirmed ({r.Why}): the limit to return to stays recorded, off puts it back");
            return written;
        }
        // Refused: nothing changed, nothing is owed.
        notes.Add($"note: gpu cap not set ({r.Why})");
        ecoFlag.PrevGpuLimitW = null;
        ecoFlag.GpuCapW = null;
        return WriteFlag(path, ecoFlag);
    }

    private void ActivatePowerSaver(string ret, List<string> notes)
    {
        var r = PowerCfg("/setactive", SaverPlan);
        notes.Add(r.Code == 0 ? $"plan: Power saver on; returns to {ret}" : $"warn: the Power saver plan could not be set ({r.LastLine}): the power plan is unchanged");
    }

    /// <summary>The end task after eco is written · the note it leaves, null = none.</summary>
    private string? EcoEndTask(string path, bool keep, bool station, string prev, string keptPlan, string ret, PmFlag written)
    {
        if (keep)
        {
            // A kept manual eco that now owes a plan gets the end task it could not register without one.
            if (prev.Length > 0 && !string.Equals(prev, keptPlan, StringComparison.Ordinal) && written.UntilAt is { } keptUntil && !EndTaskPresent())
                return EndTaskNote(RegisterEndTask(path, keptUntil, written.Until), ret);
            return null;
        }
        if (prev.Length == 0) return null;
        if (station)
        {
            RemoveEndTask();   // no end time, so no end task; one a manual eco left behind goes
            return null;
        }
        var r = written.UntilAt is { } untilAt ? RegisterEndTask(path, untilAt, written.Until) : new PmToolResult(-1, ["no end time"]);
        return EndTaskNote(r, ret);
    }

    private string EndTaskNote(PmToolResult r, string plan) => r.Code == 0 ? $"end task: {EndTask} registered"
        : $"warn: the end task {EndTask} could not be registered ({r.LastLine}): the power plan {plan} will not come back at the end time, only on power-mode.ps1 off";

    private int Adopt(string path, PmArgs a)
    {
        var notes = new List<string>();
        PmFlag written;
        string plan;
        try
        {
            if (AdoptReturnPlan(a) is not { } chosen) return 2;
            plan = chosen;
            var plans = Plans();
            if (plans is null || !plans.All.Contains(plan, StringComparer.Ordinal)) { Say($"power mode: COULD NOT RUN: the power plan {plan} is not on this machine"); return 2; }
            var flag = ReadFlag(path);
            if (flag is null || !string.Equals(flag.Mode, "eco", StringComparison.Ordinal)) { Say("power mode: COULD NOT RUN: -Adopt needs an eco that is on"); return 2; }
            written = WriteFlag(path, new PmWrite
            {
                Mode = "eco", Since = flag.RawSince, Until = flag.Until, UntilAt = flag.UntilAt, Source = flag.Source, PrevPlan = plan,
                Battery = flag.Battery, PrevGpuLimitW = flag.PrevGpuLimitW, GpuCapW = flag.GpuCapW,
            });
        }
        catch (Exception e) when (Fails(e)) { Say($"power mode: COULD NOT RUN: {e.Message}"); return 2; }
        notes.Add($"plan: returns to {plan}");
        if (written.UntilAt is { } untilAt) notes.Add(EndTaskNote(RegisterEndTask(path, untilAt, written.Until), plan));
        SayAll(StatusLines(written));
        SayAll(notes);
        return 0;
    }

    /// <summary>-Adopt's -ReturnPlan checked and resolved to a plan GUID · null = refused (the line is said).</summary>
    private string? AdoptReturnPlan(PmArgs a)
    {
        if (!a.Adopt || a.ReturnPlan.Length == 0) { Say("power mode: COULD NOT RUN: pass -Adopt with -ReturnPlan balanced|high|<plan GUID>"); return null; }
        if (a.Until.Length > 0 || a.For.Length > 0) { Say("power mode: COULD NOT RUN: -Adopt keeps the end time (-Until / -For do not go with it)"); return null; }
        string plan = a.ReturnPlan switch
        {
            "balanced" => BalancedPlan,
            "high" => HighPlan,
            _ => a.ReturnPlan.ToLowerInvariant(),
        };
        if (!RegexTimeout.Matches(GuidPattern(), plan)) { Say($"power mode: COULD NOT RUN: -ReturnPlan '{a.ReturnPlan}' is not balanced, high or a plan GUID"); return null; }
        if (string.Equals(plan, SaverPlan, StringComparison.Ordinal)) { Say("power mode: COULD NOT RUN: Power saver is never the plan to return to"); return null; }
        return plan;
    }

    private int PrevPlan(string path, PmArgs a, PmConfig cfg)
    {
        PmFlag written;
        PmPlans? plans;
        string newPlan;
        try
        {
            newPlan = ResolvePlanAlias(a.Value);
            if (newPlan.Length == 0 || string.Equals(a.Value, "saver", StringComparison.Ordinal)) { Say($"power mode: COULD NOT RUN: prev-plan '{a.Value}' is not balanced, high or a plan GUID"); return 2; }
            if (string.Equals(newPlan, SaverPlan, StringComparison.Ordinal)) { Say("power mode: COULD NOT RUN: Power saver is never the plan to return to"); return 2; }
            var flag = ReadFlag(path);
            if (flag is null) { Say($"power mode: COULD NOT RUN: {path} is not a valid flag file (run on or off to replace it)"); return 2; }
            if (!string.Equals(flag.Mode, "eco", StringComparison.Ordinal)) { Say("power mode: prev-plan: no eco is on, nothing changed"); return 1; }
            plans = Plans();
            if (plans is null || !plans.All.Contains(newPlan, StringComparer.Ordinal)) { Say($"power mode: COULD NOT RUN: the power plan {newPlan} is not on this machine"); return 2; }
            written = WriteFlag(path, new PmWrite
            {
                Mode = "eco", Since = flag.RawSince, Until = flag.Until, UntilAt = flag.UntilAt, Source = flag.Source, By = flag.By,
                Replaced = flag.Replaced, Battery = flag.Battery, PrevGpuLimitW = flag.PrevGpuLimitW, GpuCapW = flag.GpuCapW, PrevPlan = newPlan,
            });
        }
        catch (Exception e) when (Fails(e)) { Say($"power mode: COULD NOT RUN: {e.Message}"); return 2; }
        // The recorded plan decides only with returnPlan previous; otherwise say what off will set.
        var to = ResolveReturnPlan(newPlan, cfg, plans);
        var notes = new List<string>(cfg.Warn)
        {
            string.Equals(to.Target, newPlan, StringComparison.Ordinal) ? $"plan: returns to {PlanLabel(newPlan, plans)}"
                : $"plan: remembered {PlanLabel(newPlan, plans)}; off returns to {PlanLabel(to.Target, plans)} (config returnPlan)",
        };
        if (written.UntilAt is { } untilAt && !EndTaskPresent())
        {
            var r = RegisterEndTask(path, untilAt, written.Until);
            notes.Add(r.Code == 0 ? $"end task: {EndTask} registered"
                : $"warn: the end task {EndTask} could not be registered ({r.LastLine}): the power plan will not come back at the end time, only on power-mode.ps1 off");
        }
        SayAll(StatusLines(written));
        SayAll(notes);
        return 0;
    }
}
