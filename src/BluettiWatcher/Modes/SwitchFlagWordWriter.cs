using System.Globalization;
using BluettiWatcher.PowerMode;

namespace BluettiWatcher.Modes;

/// <summary>
/// The flag through the switch's own flag code (<see cref="PowerModeSwitch.WriteModeWord"/>): same lock, same atomic write,
/// same format. On a thread of its own (the lock is a mutex owned by its thread), bounded by the power-mode timeout. A dry
/// run logs instead of writing and takes nothing over.
/// </summary>
/// <param name="config">The flag's path and the switch's live names.</param>
/// <param name="log">Where a dry run and a settled debt are said.</param>
/// <param name="extraEnv">More of the switch's environment (its stand-in tools in a test).</param>
internal sealed class SwitchFlagWordWriter(StationConfig config, Action<string> log, IReadOnlyDictionary<string, string>? extraEnv = null) : IFlagWordWriter
{
    public async Task<string> WriteAsync(FlagWordWrite write, CancellationToken ct)
    {
        if (config.DryRun)
        {
            log($"dry run, would set the power-mode flag to {Word(write.Word)}");
            return "";
        }
        try
        {
            return await RunAsync((sw, output) => sw.WriteModeWord(config.FlagFile, write) switch
            {
                0 => "",
                PowerModeSwitch.DirectEcoFound => IFlagWordWriter.ManualEcoTyped,
                _ => output.ToString().Trim(),
            }, ct);
        }
        catch (TimeoutException) { return "no answer in time (the write may still land)"; }
    }

    public async Task<PmFlag?> ReadAsync(CancellationToken ct)
    {
        if (config.DryRun) return null;
        try { return await RunAsync((sw, _) => sw.ReadForEngine(config.FlagFile), ct); }
        catch (TimeoutException) { return null; }
    }

    public async Task<string> SettleAsync(PmFlag seen, DebtStep plan, DebtStep gpu, CancellationToken ct)
    {
        if (config.DryRun) return "dry run";
        try
        {
            return await RunAsync((sw, output) =>
            {
                int code = sw.SettleDirectEco(config.FlagFile, seen, plan, gpu);
                string said = output.ToString().Trim();
                if (code != 0) return said;
                foreach (var line in said.Split('\n', StringSplitOptions.RemoveEmptyEntries)) log($"power-mode flag: {line.TrimEnd()}");
                return "";
            }, ct);
        }
        catch (TimeoutException) { return "no answer in time (the write may still land)"; }
    }

    private Task<T> RunAsync<T>(Func<PowerModeSwitch, StringWriter, T> use, CancellationToken ct)
    {
        var vars = PowerModeSwitch.ProcessEnvironment();
        vars.AddRange(config.PowerModeEnvironment);
        if (extraEnv is not null) vars.AddRange(extraEnv);   // later entries win
        var work = Task.Factory.StartNew(() =>
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            using var sw = new PowerModeSwitch(vars, output);
            return use(sw, output);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        return work.WaitAsync(TimeSpan.FromSeconds(config.PowerModeTimeoutSec), ct);
    }

    public static string Word(FlagWord word) => word switch
    {
        FlagWord.Eco => "eco",
        FlagWord.Emergency => "emergency",
        _ => "normal",
    };
}
