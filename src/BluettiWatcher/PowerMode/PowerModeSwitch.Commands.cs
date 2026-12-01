using System.Globalization;

namespace BluettiWatcher.PowerMode;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed partial class PowerModeSwitch
{
    internal const string Usage = "usage: power-mode.ps1 on|off|status|eco|battery|prev-plan <balanced|high|plan GUID>|gpu-task install [-RestoreWatts <W>]|remove|status [-Until HH:mm | -For <minutes>] [-Source manual|station] [-Path <flag file>]";
    private const string StatusVerb = "status";
    private const string ModeNormal = "normal";
    private const string SchTasksExe = "schtasks.exe";
    private static readonly string[] Actions = ["on", "off", StatusVerb, "eco", "end", "battery", "prev-plan", "gpu-task"];
    private static readonly string[] Levels = ["ok", "low", "critical", "hibernating"];

    private static bool Fails(Exception e) => e is not PowerModeExitException;

    /// <summary><c>BluettiWatcher.exe power-mode &lt;args&gt;</c>: the exit code (0 · 1 · 2, as power-mode.ps1).</summary>
    public int Run(IReadOnlyList<string> args)
    {
        try
        {
            StartStandInHost();
            return RunCore(args);
        }
        catch (PowerModeExitException e) { return e.Code; }
        // Whatever else goes wrong ends the command as the scripts' own catch did: the line, exit 2; nothing escapes to the
        // process (a crash code) or, in the service, to the poller.
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Say($"power mode: COULD NOT RUN: {e.Message}");
            return 2;
        }
        finally { StopStandInHost(); }
    }

    private int RunCore(IReadOnlyList<string> args)
    {
        PmArgs a;
        try { a = PmArgs.Parse(args); }
        catch (ArgumentException e)
        {
            Say($"power mode: COULD NOT RUN: {e.Message}");
            return 2;
        }
        bool names = a.FlagFile is not null || a.Mutex is not null || a.TaskPrefix is not null || a.ExtraReaders is not null;
        if (names && !string.Equals(a.Action, "end", StringComparison.Ordinal))
        {
            Say("power mode: COULD NOT RUN: -FlagFile, -Mutex, -TaskPrefix and -ExtraReaders go with end");
            return 2;
        }
        ApplyNameArgs(a);
        string path;
        try
        {
            LoadNames();
            path = FlagPathOf(a.Path);
        }
        catch (Exception e) when (Fails(e))
        {
            Say($"power mode: COULD NOT RUN: {e.Message}");
            return 2;
        }
        // Test seam (POWER_MODE_TEST=1): a failure no command line expects.
        if (string.Equals(Env("POWER_MODE_TEST"), "1", StringComparison.Ordinal) && string.Equals(Env("POWER_MODE_TEST_FAULT"), "unexpected", StringComparison.Ordinal)) throw new NotSupportedException("test fault");
        var cfg = ReadConfig(path);
        if (!Actions.Contains(a.Action)) { Say(Usage); return 2; }
        if (a.Source is not ("manual" or StationSource)) { Say($"power mode: COULD NOT RUN: -Source '{a.Source}' is not manual or station"); return 2; }
        if (string.Equals(a.Action, StatusVerb, StringComparison.Ordinal)) return Status(path, cfg);
        if (string.Equals(a.Action, "gpu-task", StringComparison.Ordinal)) return GpuTask(a);
        // Asked without the flag's lock: the service takes it to write.
        if (ThroughService(path, a) is { } answered) return answered;
        if (string.Equals(a.Action, "end", StringComparison.Ordinal)) return End(path, a.TaskUntil);

        // Every write from here on holds the flag's lock: read, decide and write happen under it.
        using var flagLock = TryEnterLock(out string lockError);
        if (flagLock is null)
        {
            Say($"power mode: COULD NOT RUN: {lockError}");
            return 2;
        }
        return RunUnderLock(path, a, cfg);
    }

    /// <summary>-FlagFile, -Mutex, -TaskPrefix and -ExtraReaders into the environment the command reads its names from.</summary>
    private void ApplyNameArgs(PmArgs a)
    {
        if (a.FlagFile is { Length: > 0 })
        {
            // As the end task: the four names come from the arguments alone; an absent one is empty (the default), never a
            // value the user's saved environment carries, which would widen the trusted readers.
            SetEnv("POWER_MODE_FILE", a.FlagFile);
            SetEnv("POWER_MODE_MUTEX", a.Mutex ?? "");
            SetEnv("POWER_MODE_TASK_PREFIX", a.TaskPrefix ?? "");
            SetEnv("POWER_MODE_EXTRA_READERS", a.ExtraReaders ?? "");
            return;
        }
        if (a.Mutex is { Length: > 0 }) SetEnv("POWER_MODE_MUTEX", a.Mutex);
        if (a.TaskPrefix is { Length: > 0 }) SetEnv("POWER_MODE_TASK_PREFIX", a.TaskPrefix);
        if (a.ExtraReaders is { Length: > 0 }) SetEnv("POWER_MODE_EXTRA_READERS", a.ExtraReaders);
    }

    /// <summary>The writing commands; the caller holds the flag's lock.</summary>
    private int RunUnderLock(string path, PmArgs a, PmConfig cfg)
    {
        if (string.Equals(a.Action, "battery", StringComparison.Ordinal)) return Battery(path, a, cfg);
        if (!string.Equals(a.Action, "eco", StringComparison.Ordinal) && (a.Adopt || a.ReturnPlan.Length > 0)) { Say("power mode: COULD NOT RUN: -Adopt / -ReturnPlan go with eco"); return 2; }
        if (string.Equals(a.Action, "eco", StringComparison.Ordinal) && (a.Adopt || a.ReturnPlan.Length > 0)) return Adopt(path, a);
        if (string.Equals(a.Action, "prev-plan", StringComparison.Ordinal)) return PrevPlan(path, a, cfg);
        if (string.Equals(a.Action, "eco", StringComparison.Ordinal)) return Eco(path, a, cfg);
        return OnOff(path, a, cfg);
    }

    private int Status(string path, PmConfig cfg)
    {
        var flag = ReadFlag(path);
        if (flag is null) { Say($"power mode: COULD NOT READ {path} (not a valid flag file)"); return 2; }
        SayAll(StatusLines(flag));
        SayAll(cfg.Warn);
        bool owesGpu = Truthy(flag.PrevGpuLimitW);
        if (flag is { Mode: "eco", By: StationSource, Owes: false })
        {
            // The modes engine's eco: its journal returns the plan and the GPU limit, nothing is owed in the flag.
            Say(ServicePort(path) is null
                ? "eco: applied by the service; service not running: it returns the plan and the GPU limit when it starts"
                : "eco: applied by the service, which returns the plan and the GPU limit");
            if (flag.Battery is { } reading) SayStatusBattery(reading);
            return 1;
        }
        if (flag.PrevPlan.Length > 0 || string.Equals(flag.Raw, "eco", StringComparison.Ordinal)) SayStatusPlan(flag, cfg);
        if (owesGpu) SayGpuOwed(flag);
        // The stuck state: the card at its minimum and no limit recorded, so no off will ever lift it. Named, never guessed.
        if (!owesGpu && flag.Mode is "eco" or ModeNormal && GpuSeam) SayGpuStuck();
        // The tasks a caller that is not elevated needs to set the limit, while eco owes or may set one.
        if (cfg.GpuCap && GpuSeam && (string.Equals(flag.Raw, "eco", StringComparison.Ordinal) || owesGpu)) SayGpuHelpers();
        if (flag.Battery is { } b) SayStatusBattery(b);
        return !string.Equals(flag.Mode, ModeNormal, StringComparison.Ordinal) ? 1 : 0;
    }

    /// <summary>The plan `off` will set, by name, and the plan that was active before eco when it is another; the end task.</summary>
    private void SayStatusPlan(PmFlag flag, PmConfig cfg)
    {
        var plans = Plans();
        string owed = OwedPlan(flag, plans);
        if (owed.Length == 0) Say("plan: nothing to return to");
        else
        {
            var to = ResolveReturnPlan(owed, cfg, plans);
            string before = flag.PrevPlan.Length > 0 && !string.Equals(flag.PrevPlan, to.Target, StringComparison.Ordinal) ? $"; before eco: {PlanLabel(flag.PrevPlan, plans)}" : "";
            Say($"plan: returns to {PlanLabel(to.Target, plans)}{before}");
        }
        Say($"end task: {EndTask} {(EndTaskPresent() ? "present" : "absent")}");
    }

    /// <summary>The GPU limit eco owes, and the limit in force now.</summary>
    private void SayGpuOwed(PmFlag flag)
    {
        Say($"gpu cap: {(Truthy(flag.GpuCapW) ? $"{Watts(flag.GpuCapW!.Value)} W" : "on")} (returns to {Watts(flag.PrevGpuLimitW!.Value)} W)");
        // The limit in force now, read from the card: a driver or display power transition can put the default back.
        if (GpuSeam) Say(GpuLiveLine(GpuLimitNow(), flag));
    }

    private static string GpuLiveLine(double? live, PmFlag flag)
    {
        if (live is not { } l) return "gpu live: no answer from nvidia-smi";
        if (Truthy(flag.GpuCapW) && Math.Abs(l - flag.GpuCapW!.Value) >= 0.5) return $"gpu live: {Watts(l)} W - MISMATCH, not the cap {Watts(flag.GpuCapW.Value)} W (something else set it)";
        return $"gpu live: {Watts(l)} W";
    }

    private void SayGpuStuck()
    {
        var q = GpuLimits();
        if (q.Error.Length == 0 && q.Limit <= q.Min + 0.5 && q.Default > q.Min + 0.5)
            Say($"gpu: at minimum {Watts(q.Min)} W with nothing recorded to restore - run `nvidia-smi -pl {Watts(q.Default)}` elevated");
    }

    private void SayGpuHelpers()
    {
        var c = GpuTaskWatts(GpuCapTask);
        var re = GpuTaskWatts(GpuRestoreTask);
        Say(string.Equals(c.State, "ok", StringComparison.Ordinal) && string.Equals(re.State, "ok", StringComparison.Ordinal)
            ? $"gpu helper: {GpuCapTask} {Num(c.Watts ?? 0)} W, {GpuRestoreTask} {Num(re.Watts ?? 0)} W"
            : "gpu helper: not registered (an elevated shell: power-mode.ps1 gpu-task install)");
    }

    private void SayStatusBattery(PmBattery b)
    {
        string when;
        try { when = FormatTime(b.AtAt!.Value); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { Skip(e); when = b.At; }
        string grid = b.Mains switch
        {
            true => ", mains on",
            false => ", mains off",
            null => "",
        };
        Say($"battery: {Watts(b.Soc)} % ({b.Level}{grid}) at {when}");
    }

    private int GpuTask(PmArgs a)
    {
        string[] tasks = [GpuCapTask, GpuRestoreTask];
        if (a.Value is not ("install" or "remove" or StatusVerb)) { Say("usage: power-mode.ps1 gpu-task install [-RestoreWatts <W>]|remove|status"); return 2; }
        if (string.Equals(a.Value, StatusVerb, StringComparison.Ordinal)) return GpuTaskStatus(tasks);
        if (string.Equals(Env("POWER_MODE_ELEVATED"), "0", StringComparison.Ordinal) || !RealElevation()) { Say($"power mode: COULD NOT RUN: gpu-task {a.Value} needs an elevated shell"); return 2; }
        string[] keep = ["POWER_MODE_FILE", "POWER_MODE_MUTEX", "POWER_MODE_TASK_PREFIX", "POWER_MODE_EXTRA_READERS"];
        var seams = _env.Keys.Where(k => k.StartsWith("POWER_MODE_", StringComparison.OrdinalIgnoreCase) && !keep.Contains(k, StringComparer.Ordinal))
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (seams.Count > 0) { Say($"power mode: COULD NOT RUN: gpu-task {a.Value} takes no test seam, unset {string.Join(", ", seams)}"); return 2; }
        if (string.Equals(a.Value, "remove", StringComparison.Ordinal)) return GpuTaskRemove(tasks);
        return GpuTaskInstall(a);
    }

    private int GpuTaskStatus(string[] tasks)
    {
        bool all = true;
        foreach (var name in tasks)
        {
            var t = GpuTaskWatts(name);
            if (string.Equals(t.State, "ok", StringComparison.Ordinal)) { Say($"gpu helper: {name} sets {Num(t.Watts ?? 0)} W"); continue; }
            all = false;
            Say(string.Equals(t.State, "missing", StringComparison.Ordinal) ? $"gpu helper: {name} not registered (an elevated shell: power-mode.ps1 gpu-task install)"
                : $"gpu helper: {name} is registered but its action is not System32 nvidia-smi -pl <watts>: run gpu-task install again");
        }
        if (GpuSeam)
        {
            var live = GpuLimitNow();
            Say($"gpu live: {(live is { } l ? $"{Watts(l)} W" : "no answer from nvidia-smi")}");
        }
        return all ? 0 : 1;
    }

    private int GpuTaskRemove(string[] tasks)
    {
        foreach (var name in tasks)
        {
            var r = RealTool(SchTasksExe, ["/delete", "/tn", name, "/f"]);
            Say($"gpu helper: {name} {(r.Code == 0 ? "removed" : $"not removed ({r.LastLine})")}");
        }
        return 0;
    }

    private int GpuTaskInstall(PmArgs a)
    {
        var q = RealTool("nvidia-smi.exe", ["--query-gpu=power.min_limit,power.max_limit,power.default_limit", "--format=csv,noheader,nounits"]);
        var nums = ParseWattsRow(q.Out.Count > 0 ? q.Out[0] : "");
        if (q.Code != 0 || nums.Count != 3) { Say($"power mode: COULD NOT RUN: nvidia-smi did not report the power limit range ({q.LastLine})"); return 2; }
        var plan = ResolveGpuTaskWatts(nums[0], nums[1], nums[2], a.RestoreWatts);
        if (plan.Error.Length > 0) { Say($"power mode: COULD NOT RUN: gpu-task install: {plan.Error}"); return 2; }
        bool failed = false;
        foreach (var (name, watts) in new[] { (GpuCapTask, plan.Cap), (GpuRestoreTask, plan.Restore) })
        {
            if (!RegisterGpuHelper(name, watts)) failed = true;
        }
        return failed ? 1 : 0;
    }

    /// <summary>The numbers of one CSV row, the cells that are not numbers left out.</summary>
    private static List<double> ParseWattsRow(string row)
    {
        var nums = new List<double>();
        foreach (var cell in row.Split(',').Select(c => c.Trim()))
        {
            if (double.TryParse(cell, NumberStyles.Float, Inv, out var n)) nums.Add(n);
        }
        return nums;
    }

    /// <summary>One GPU task registered and read back · true = registered exactly as written.</summary>
    private bool RegisterGpuHelper(string name, int watts)
    {
        // A task of that name registered before (by anyone) goes first: its security and principal are never inherited.
        // The literal stays on this line: PmGpuTaskTests reads it from the source.
        _ = RealTool("schtasks.exe", ["/delete", "/tn", name, "/f"]);
        var r = RegisterGpuTask(name, GpuTaskXml(MeSid(), name, watts));
        // What was registered is read back: a task whose action is not exactly the one written is deleted again.
        var back = RealTool(SchTasksExe, ["/query", "/tn", name, "/xml"]);
        var t = back.Code == 0 ? ParseGpuTaskXml(string.Join('\n', back.Out)) : new PmGpuTask("missing", null);
        if (r.Code == 0 && string.Equals(t.State, "ok", StringComparison.Ordinal) && t.Watts == watts) { Say($"gpu helper: {name} registered: nvidia-smi -pl {Num(watts)} (highest run level, on demand)"); return true; }
        if (string.Equals(t.State, ForeignTask, StringComparison.Ordinal)) _ = RealTool(SchTasksExe, ["/delete", "/tn", name, "/f"]);
        Say($"power mode: gpu-task install: the task {name} was not registered as written ({r.LastLine})");
        return false;
    }

    private int Battery(string path, PmArgs a, PmConfig cfg)
    {
        PmFlag flag;
        double soc;
        try
        {
            if (!double.TryParse(a.Soc, NumberStyles.Float, Inv, out soc) || soc < 0 || soc > 100) { Say($"power mode: COULD NOT RUN: -Soc '{a.Soc}' is not 0-100"); return 2; }
            if (!Levels.Contains(a.Level)) { Say($"power mode: COULD NOT RUN: -Level '{a.Level}' is not ok, low, critical or hibernating"); return 2; }
            if (a.Mains is not ("on" or "off")) { Say($"power mode: COULD NOT RUN: -Mains '{a.Mains}' is not on or off"); return 2; }
            double? hib = null;
            if (a.HibernateAt.Length > 0)
            {
                if (!double.TryParse(a.HibernateAt, NumberStyles.Float, Inv, out var h) || h < 0 || h > 100) { Say($"power mode: COULD NOT RUN: -HibernateAt '{a.HibernateAt}' is not 0-100"); return 2; }
                hib = h;
            }
            var read = ReadFlag(path);
            if (read is null) { Say($"power mode: COULD NOT RUN: {path} is not a valid flag file (run on or off to replace it)"); return 2; }
            flag = read;
            // Test seam: hold between the read and the write, so a test can prove another writer waits for the lock.
            if (_testHoldMs is { } holdMs)
            {
                File.WriteAllText(path + ".held", "");
                Thread.Sleep(holdMs);
            }
            var battery = new PmBattery { Soc = soc, At = Iso(Now), Level = a.Level, Mains = string.Equals(a.Mains, "on", StringComparison.Ordinal), HibernateAt = hib };
            // Everything else exactly as written: the raw mode and since, so an eco past its end stays that flag.
            _ = WriteFlag(path, new PmWrite
            {
                Mode = flag.Raw, Since = flag.RawSince, Until = flag.Until, Source = flag.Source, By = flag.By, PrevPlan = flag.PrevPlan,
                Replaced = flag.Replaced, Battery = battery, PrevGpuLimitW = flag.PrevGpuLimitW, GpuCapW = flag.GpuCapW,
            });
        }
        catch (Exception e) when (Fails(e)) { Say($"power mode: COULD NOT RUN: {e.Message}"); return 2; }
        Say($"battery: {Watts(soc)} % ({a.Level}, mains {a.Mains})");
        // The drift check rides on the station's reading: eco, or an emergency over it; never a normal flag.
        if (flag.Mode is "eco" or "emergency")
        {
            var recap = new List<string>();
            GpuRecap(flag, cfg, recap);
            SayAll(recap);
        }
        return 0;
    }
}
