using System.Diagnostics;
using System.Globalization;
using BluettiWatcher.Decision;
using BluettiWatcher.PowerMode;

namespace BluettiWatcher.Io;

/// <summary>
/// The command lines, in one place so they can follow power-mode.ps1:
/// station eco = <c>eco -Source station</c> (no end time; lasts until off) · station emergency = <c>on -Source station</c> ·
/// lift (mains back, and the page's Max) = <c>off -Source station</c> (every mode lifted, Balanced + Best performance paid
/// back) · battery = <c>battery -Soc -Level -Mains -HibernateAt</c>.
/// Each runs in this process (<c>BluettiWatcher.exe power-mode ... -Path &lt;flag&gt;</c>, <paramref name="inProcess"/>), only
/// at a transition, with POWER_MODE_FILE, POWER_MODE_MUTEX, POWER_MODE_TASK_PREFIX and POWER_MODE_EXTRA_READERS in its
/// environment. A configured script (<c>powerMode.script</c>, <c>--power-mode</c>) or no in-process runner = the script
/// through <c>pwsh -NoProfile -File &lt;script&gt;</c>, windowless.
/// </summary>
internal sealed class PowerModeAdapter(StationConfig config, IProcessRunner runner, Action<string> log, IPowerModeRunner? inProcess = null) : IPowerModeActions
{
    public static IReadOnlyList<string> EcoArgs { get; } = ["eco", "-Source", "station"];
    public static IReadOnlyList<string> EmergencyArgs { get; } = ["on", "-Source", "station"];
    public static IReadOnlyList<string> LiftArgs { get; } = ["off", "-Source", "station"];

    /// <summary>
    /// The flag's level word (ok, low, critical, hibernating). From the warning on the flag says hibernating: the hook's
    /// "the PC hibernates at N %: save now" is the warning, and the flag format stays as installed switches read it.
    /// </summary>
    public static string FlagLevel(Level level) => level switch
    {
        Level.Low => "low",
        Level.Critical => "critical",
        Level.Warning => "hibernating",
        _ => "ok",
    };

    public static IReadOnlyList<string> BatteryArgs(BatteryReport b, double hibernateAt)
    {
        var inv = CultureInfo.InvariantCulture;
        return ["battery", "-Soc", b.Soc.ToString("0.##", inv), "-Level", FlagLevel(b.Level),
            "-Mains", b.Mains ? "on" : "off", "-HibernateAt", hibernateAt.ToString("0.##", inv)];
    }

    /// <summary>The full argument list for pwsh.</summary>
    public IReadOnlyList<string> PowerModeCommand(IReadOnlyList<string> args) =>
        ["-NoProfile", "-NonInteractive", "-File", config.PowerModeScript, .. args, "-Path", config.FlagFile];

    /// <summary>The arguments of <c>BluettiWatcher.exe power-mode</c>, the in-process switch.</summary>
    public IReadOnlyList<string> SwitchCommand(IReadOnlyList<string> args) => [.. args, "-Path", config.FlagFile];

    /// <summary>In this process unless a script is configured (or no in-process runner was given).</summary>
    public bool InProcess => inProcess is not null && string.IsNullOrEmpty(config.PowerMode.Script);

    public Task<ActionResult> StationEcoAsync(CancellationToken ct) => RunAsync(EcoArgs, ct);
    public Task<ActionResult> StationEmergencyAsync(CancellationToken ct) => RunAsync(EmergencyArgs, ct);
    public Task<ActionResult> LiftAsync(CancellationToken ct) => RunAsync(LiftArgs, ct);
    public Task<ActionResult> BatteryAsync(BatteryReport battery, double hibernateAt, CancellationToken ct) =>
        RunAsync(BatteryArgs(battery, hibernateAt), ct);

    private async Task<ActionResult> RunAsync(IReadOnlyList<string> switchArgs, CancellationToken ct)
    {
        var args = InProcess ? SwitchCommand(switchArgs) : PowerModeCommand(switchArgs);
        string line = CommandLine(args);
        if (config.DryRun)
        {
            log($"dry run, would run: {line}");
            return new ActionResult(false, ActionResult.DryRunExit, line, "dry run");
        }
        long started = Stopwatch.GetTimestamp();
        var timeout = TimeSpan.FromSeconds(config.PowerModeTimeoutSec);
        var r = InProcess ? await inProcess!.RunAsync(args, timeout, ct, config.PowerModeEnvironment)
            : await runner.RunAsync(config.PwshPath, args, timeout, ct, config.PowerModeEnvironment);
        string last;
        if (r.Lines.Count > 0) last = r.Lines[^1];
        else last = r.TimedOut ? "timed out" : "";
        bool ok = r.ExitCode == 0 && !r.TimedOut;
        // The log line is short (the mode, the exit, the time); a failure adds the last output line, and its event keeps the whole command.
        string ms = ((long)Stopwatch.GetElapsedTime(started).TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
        LogOutcome(switchArgs[0], r, ms, ok, last);
        return new ActionResult(ok, r.ExitCode, line, last);
    }

    private string CommandLine(IReadOnlyList<string> args) =>
        (InProcess ? "BluettiWatcher.exe power-mode" : config.PwshPath) + " " + string.Join(' ', args.Select(a => a.Contains(' ', StringComparison.Ordinal) ? $"\"{a}\"" : a));

    /// <summary>
    /// The verb is switchArgs[0] on both paths (the pwsh arguments put it after -File &lt;script&gt;, the exe's right at the start).
    /// </summary>
    private void LogOutcome(string verb, ProcessResult r, string ms, bool ok, string last)
    {
        // An in-process command that timed out is not over: it finishes on its own and may still write the flag.
        if (r.TimedOut && InProcess) log($"power-mode {verb} -> no answer in {ms} ms, still running (it may yet write the flag)");
        else log($"power-mode {verb} -> exit {r.ExitCode} in {ms} ms{(ok ? "" : ": " + last)}");
        // A step that failed or was not confirmed (warn: / note:) is never silent: exit 0 means the flag is written, not that
        // the plan or the GPU cap took; the plan recorded and the one returned to (plan:) say what the switch did to Windows.
        // The battery call is left out: it runs on every reading change and repeats them.
        if (string.Equals(verb, "battery", StringComparison.Ordinal)) return;
        foreach (var l in r.Lines.Where(l => l.StartsWith("warn: ", StringComparison.Ordinal) || l.StartsWith("note: ", StringComparison.Ordinal)
            || l.StartsWith("plan: ", StringComparison.Ordinal)))
            log($"power-mode {verb}: {l}");
    }
}
