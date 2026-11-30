using System.Globalization;

namespace BluettiWatcher.PowerMode;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed partial class PowerModeSwitch
{
    private int OnOff(string path, PmArgs a, PmConfig cfg)
    {
        bool on = string.Equals(a.Action, "on", StringComparison.Ordinal);
        string want = on ? "emergency" : ModeNormal;
        var notes = new List<string>(cfg.Warn);
        PmFlag? flag, written = null;
        try
        {
            flag = ReadFlag(path);
            // Off pays what eco left owed, an emergency over it included: the plan and the GPU power limit.
            string owed = !on && flag is not null ? OwedPlan(flag, null) : "";
            if (owed.Length > 0 || (!on && Truthy(flag?.PrevGpuLimitW))) written = PayEcoDebt(path, a, cfg, flag!, owed, notes);
            else if (!(flag is not null && string.Equals(flag.Mode, want, StringComparison.Ordinal))) written = SetMode(path, a, cfg, flag, on, want, notes);
        }
        catch (Exception e) when (Fails(e)) { Say($"power mode: COULD NOT RUN: {e.Message}"); return 2; }
        SayOnOff(flag, written, on);
        SayAll(notes);
        return 0;
    }

    /// <summary>
    /// Off with a debt (<paramref name="owed"/> plan or a recorded GPU limit; <paramref name="flag"/> is there): off lifts every
    /// mode, the station's (mains back) and the user's alike. An eco that ended keeps its `since`.
    /// </summary>
    private PmFlag PayEcoDebt(string path, PmArgs a, PmConfig cfg, PmFlag flag, string owed, List<string> notes)
    {
        string left = RestorePlan(owed, notes, cfg);
        double? gpuLeft = RestoreGpuLimit(flag, cfg, notes);
        RemoveEndTask();
        return WriteFlag(path, new PmWrite
        {
            Mode = ModeNormal, By = a.Source, PrevPlan = left, Battery = flag.Battery, Since = string.Equals(flag.Mode, ModeNormal, StringComparison.Ordinal) ? flag.Since : "",
            PrevGpuLimitW = gpuLeft, GpuCapW = Truthy(gpuLeft) ? flag.GpuCapW : null,
        });
    }

    /// <summary>On, or off with nothing owed: the flag rewritten to <paramref name="want"/>, the rest of it kept.</summary>
    private PmFlag SetMode(string path, PmArgs a, PmConfig cfg, PmFlag? flag, bool on, string want, List<string> notes)
    {
        string prev = flag?.PrevPlan ?? "";
        // The station's emergency over the user's eco remembers that eco, so the status line still names its end time.
        PmReplaced? keep = on && string.Equals(a.Source, StationSource, StringComparison.Ordinal) && flag is not null && string.Equals(flag.Mode, "eco", StringComparison.Ordinal) && string.Equals(flag.Source, "manual", StringComparison.Ordinal) && flag.UntilAt is { } ua
            ? new PmReplaced(flag.RawSince, flag.Until, ua) : null;
        // An eco that owes no plan and recorded no limit: the GPU is left alone (RestoreGpuLimit only says so).
        if (!on && flag is not null) _ = RestoreGpuLimit(flag, cfg, notes);
        var written = WriteFlag(path, new PmWrite
        {
            Mode = want, PrevPlan = prev, Battery = flag?.Battery, Replaced = keep, Source = on ? a.Source : "", By = on ? "" : a.Source,
            PrevGpuLimitW = flag?.PrevGpuLimitW, GpuCapW = flag?.GpuCapW,
        });
        if (prev.Length > 0)
        {
            // Emergency over eco: Power saver stays, the plan to return to stays, the end task goes (no end time).
            RemoveEndTask();
            notes.Add($"plan: Power saver stays on; returns to {ResolveReturnPlan(prev, cfg, Plans()).Target} on off");
        }
        return written;
    }

    private void SayOnOff(PmFlag? flag, PmFlag? written, bool on)
    {
        if (written is not null) SayAll(StatusLines(written, flag is not null ? "" : " (replaced an unreadable flag file)"));
        else SayAll(StatusLines(flag!, on ? " (already on, since kept)" : " (already off, since kept)"));
    }

    /// <summary>
    /// The end of an eco (power-mode-end.ps1, what the end task runs): an eco flag whose `until` has passed, or equals
    /// <paramref name="taskUntil"/>, pays its owed plan and GPU limit, is rewritten to normal since that `until`, and the
    /// task goes. A flag that is not eco is left alone (a task that still calls is stale and goes). Exit 0 · 2.
    /// </summary>
    private int End(string path, string taskUntil)
    {
        var notes = new List<string>();
        using (var flagLock = TryEnterLock(out string lockError))
        {
            if (flagLock is null) { Say($"power mode: COULD NOT RUN: {lockError}"); return 2; }
            if (EndUnderLock(path, taskUntil, notes) is { } code) return code;
        }
        Say("power mode: normal (eco ended)");
        SayAll(notes);
        return 0;
    }

    /// <summary>The end's read, decision and write, under the lock · null = ended (the caller prints it) · else the exit code.</summary>
    private int? EndUnderLock(string path, string taskUntil, List<string> notes)
    {
        try
        {
            var flag = ReadFlag(path);
            if (flag is null) { Say($"power mode: COULD NOT READ {path} (not a valid flag file)"); return 2; }
            bool fromTask = DateTimeOffset.TryParse(taskUntil, Inv, DateTimeStyles.None, out var taskAt);
            if (!string.Equals(flag.Raw, "eco", StringComparison.Ordinal) || flag.UntilAt is null)
            {
                if (fromTask) RemoveEndTask();
                SayAll(StatusLines(flag, " (end: no eco to end)"));
                return 0;
            }
            // A later eco replaced the task this call came from, or it is a manual call ahead of time: not due.
            bool due = flag.Expired || (fromTask && taskAt == flag.UntilAt.Value);
            if (!due) { SayAll(StatusLines(flag, " (end: not due, eco runs on)")); return 0; }
            var cfg = ReadConfig(path);
            notes.AddRange(cfg.Warn);
            string left = RestorePlan(OwedPlan(flag, null), notes, cfg);
            double? gpuLeft = RestoreGpuLimit(flag, cfg, notes);
            double? capLeft = Truthy(gpuLeft) ? flag.GpuCapW : null;
            string text = "{ " + FormatFields(ModeNormal, flag.Until, "", "", "", left, gpuLeft, capLeft, null, flag.Battery) + " }\n";
            InitFlagDir(path);
            ReplaceFile(path, text, (tmp, target) =>
            {
                if (File.Exists(target)) File.Replace(tmp, target, null);
                else File.Move(tmp, target);
            }, "the flag file could not be replaced in 10 tries: ");
            RemoveEndTask();
            return null;
        }
        catch (Exception e) when (Fails(e)) { Say($"power mode: COULD NOT RUN: {e.Message}"); return 2; }
    }
}
