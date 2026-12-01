using System.Globalization;
using System.Text.Json.Nodes;

namespace BluettiWatcher.PowerMode;

/// <summary>
/// With the modes engine running, a manual <c>eco</c>, <c>off</c> and <c>end</c> ask the service and write nothing
/// themselves; what they report is read back from the flag. No service = the direct commands, which the service takes over
/// when it starts.
/// </summary>
internal sealed partial class PowerModeSwitch
{
    /// <summary>Where the running service writes its port, beside the flag its modes engine owns.</summary>
    internal const string ServiceFileName = "power-mode.service.json";

    /// <summary>How long a command waits for a change the service accepted (POWER_MODE_SERVICE_WAIT_MS).</summary>
    private const int ServiceWaitMs = 60000;

    /// <summary>
    /// Set by the service for every program it starts: one that a mode action runs is waited for by the change it belongs to,
    /// so a command that asked the service from there would wait on itself.
    /// </summary>
    internal const string ServiceChildVariable = "BLUETTI_WATCHER_CHILD";

    private const string PowerModeRoute = "api/power-mode";

    private static string ServiceFile(string flagPath) => Path.Combine(Path.GetDirectoryName(flagPath) ?? "", ServiceFileName);

    /// <summary>The running service names its port to the command line; the line to log when it could not, else null.</summary>
    public string? PublishService(string flagPath, int port)
    {
        try
        {
            LoadNames();
            string path = FlagPathOf(flagPath);
            InitFlagDir(path);
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            ReplaceFile(ServiceFile(path), $"{{ \"port\": {Num(port)}, \"pid\": {Num(self.Id)}, \"started\": \"{Started(self)}\" }}\n", (tmp, target) => File.Move(tmp, target, true), $"{ServiceFileName} could not be replaced in 10 tries: ");
            return null;
        }
        catch (Exception e) when (Fails(e)) { return $"power-mode commands will not ask this service ({e.Message})"; }
    }

    /// <summary>No service takes the commands from here on (it stops, or runs no modes engine).</summary>
    public void WithdrawService(string flagPath)
    {
        try { File.Delete(ServiceFile(FlagPathOf(flagPath))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Skip(e); }   // the process it names is gone: the command goes direct
    }

    private static string Started(System.Diagnostics.Process p) => p.StartTime.ToUniversalTime().ToString("O", Inv);

    /// <summary>The running service's port · null = no service: no file, or the process it names is gone (another may have its port, or its id, by now).</summary>
    private static int? ServicePort(string path)
    {
        string file = ServiceFile(path);
        if (!File.Exists(file)) return null;
        try
        {
            return ParseObject(ReadText(file)) is { } j && Get(j, "port") is double port and > 0 and < 65536
                && Get(j, "pid") is double pid and > 0 and <= int.MaxValue && Get(j, "started") is string started && Runs((int)pid, started) ? (int)port : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Skip(e); return null; }
    }

    private static bool Runs(int pid, string started)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return string.Equals(Started(p), started, StringComparison.Ordinal);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { Skip(e); return false; }
        catch (System.ComponentModel.Win32Exception e) { Skip(e); return true; }   // there, and not this user's to look at: asked
    }

    /// <summary>A manual eco, off or end through the service · null = no service takes it: the direct command runs.</summary>
    private int? ThroughService(string path, PmArgs a)
    {
        bool manual = string.Equals(a.Source, "manual", StringComparison.Ordinal) && !a.Adopt && a.ReturnPlan.Length == 0;
        if (!manual || a.Action is not ("eco" or "off" or "end") || ServicePort(path) is not { } port) return null;
        if (Env(ServiceChildVariable).Length > 0)
        {
            Say($"power mode: COULD NOT RUN: {a.Action} was run by a program the service started (a mode action), and the service waits for it");
            return 2;
        }
        using var service = new ServiceClient(port);
        return a.Action switch
        {
            "eco" => EcoThroughService(service, path, a),
            "off" => OffThroughService(service, path),
            _ => EndThroughService(service, path, a.TaskUntil),
        };
    }

    private int? EcoThroughService(ServiceClient service, string path, PmArgs a)
    {
        if (EcoEndTime(a, station: false, out var untilAt) is { } bad) return bad;
        if (ReadFlag(path) is { Mode: "emergency" } emergency) { Say($"{StatusLine(emergency)} (eco not set: emergency is stricter; run off first)"); return 2; }
        string until = Iso(untilAt!.Value);   // a manual eco always has an end
        if (Ask(service, path, "eco", until, out var view) is { } code) return code < 0 ? null : code;
        var flag = ReadFlag(path);
        if (view.HeldEco && flag is { Mode: "eco" }) SayAll(StatusLines(flag, " (already on, kept: picked on the page, it has no end)"));
        else if (flag is { Mode: "eco" } && PmFlag.SameEnd(flag.UntilAt, DateTimeOffset.Parse(until, Inv))) SayAll(StatusLines(flag, " (by the service)"));
        else return NotConfirmed($"the service accepted eco until {FormatTime(untilAt.Value)}");
        SayAll(view.Notes);
        return 0;
    }

    private int? OffThroughService(ServiceClient service, string path)
    {
        if (ReadFlag(path) is not { } before) return null;   // unreadable: the direct off replaces it
        if (Ask(service, path, "off", null, out var view) is { } code) return code < 0 ? null : code;
        // An emergency, and a debt the service could not settle, are the direct off's, as without the engine.
        if (ReadFlag(path) is not { } after || string.Equals(after.Raw, "emergency", StringComparison.Ordinal) || (after.Owes && !string.Equals(after.Mode, "eco", StringComparison.Ordinal))) return null;
        bool hadEco = before is { Mode: "eco", UntilAt: not null };
        if (string.Equals(after.Mode, ModeNormal, StringComparison.Ordinal))
        {
            SayAll(StatusLines(after, string.Equals(before.Mode, ModeNormal, StringComparison.Ordinal) ? " (already off, since kept)" : " (by the service)"));
            return 0;
        }
        if (after.UntilAt is not null) return NotConfirmed("the service accepted off");
        SayAll(StatusLines(after, $" ({(hadEco ? "your eco ended; " : "off: ")}the service keeps eco: {view.Reason}; {(view.HeldEco ? "press Auto on the page" : "another mode is picked on the page")} to leave it)"));
        return hadEco ? 0 : 2;
    }

    private int? EndThroughService(ServiceClient service, string path, string taskUntil)
    {
        bool fromTask = DateTimeOffset.TryParse(taskUntil, Inv, DateTimeStyles.None, out var taskAt);
        // Nothing to end, or not due: the direct end says so and writes nothing.
        if (ReadFlag(path) is not { Raw: "eco", UntilAt: { } until } flag || !(flag.Expired || (fromTask && taskAt == until))) return null;
        if (Ask(service, path, "end", Iso(until), out var view) is { } code) return code < 0 ? null : code;
        var after = ReadFlag(path);
        if (after is null || after is { Raw: "eco", UntilAt: not null }) return NotConfirmed("the service accepted the end of eco");
        if (string.Equals(after.Raw, "eco", StringComparison.Ordinal)) SayAll(StatusLines(after, $" (your eco ended; the service keeps eco: {view.Reason})"));
        else if (string.Equals(after.Raw, ModeNormal, StringComparison.Ordinal)) Say("power mode: normal (eco ended)");
        else SayAll(StatusLines(after, " (end: no eco to end)"));
        return 0;
    }

    /// <summary>
    /// Asks, and waits until the change ran. null = done, <paramref name="view"/> is how things stand · -1 = no service (or
    /// not this flag's): nothing was asked · 2 = refused, or what became of it is not known (the line says which).
    /// </summary>
    private int? Ask(ServiceClient service, string path, string action, string? until, out ServiceView view)
    {
        view = ServiceView.None;
        var body = new JsonObject { ["action"] = action, ["flag"] = path };
        if (until is not null) body["until"] = until;
        var answer = service.Post(PowerModeRoute, body.ToJsonString());
        if (answer.Status is ServiceAnswer.NoService or 404 or 405) return -1;
        if (answer.Status == ServiceAnswer.NoAnswer) return NotConfirmed($"the service did not answer ({answer.Body})");
        if (answer.Status is not (200 or 202)) { Say($"power mode: COULD NOT RUN: {answer.Body}"); return 2; }
        int waitMs = RegexTimeout.Matches(ToolTimeoutPattern(), Env("POWER_MODE_SERVICE_WAIT_MS")) ? int.Parse(Env("POWER_MODE_SERVICE_WAIT_MS"), Inv) : ServiceWaitMs;
        var waited = System.Diagnostics.Stopwatch.StartNew();
        if (ServiceView.Parse(answer.Body) is not { } first) return -1;   // not a service's answer
        view = first;
        while (view.Pending && waited.ElapsedMilliseconds < waitMs)
        {
            Thread.Sleep(250);
            answer = service.Get("api/modes");
            if (answer.Status == 200 && ServiceView.Parse(answer.Body) is { } now) view = now;
        }
        return !view.Pending ? null : NotConfirmed($"the service accepted {action} and is still applying it");
    }

    private int NotConfirmed(string what)
    {
        Say($"power mode: COULD NOT CONFIRM: {what}; `power-mode status` says what is in force");
        return 2;
    }
}
