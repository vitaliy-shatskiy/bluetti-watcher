using System.Globalization;
using System.Text.Json;
using BluettiWatcher.Io;
using BluettiWatcher.Modes;
using BluettiWatcher.PowerMode;

namespace BluettiWatcher.Install;

/// <summary>Puts back what a power mode changed: through the running service, or by the <c>power-mode off</c> command.</summary>
/// <param name="ask">One request to the service on a port: the path, and the JSON to post (null = a GET).</param>
/// <param name="commands">The power-mode command.</param>
/// <param name="delay">The pause between two looks at a change under way.</param>
internal sealed class UninstallModes(Func<int, string, string?, ServiceAnswer> ask, IPowerModeRunner commands, Func<TimeSpan, CancellationToken, Task> delay)
{
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(500);
    /// <summary>A minute, as long as the power-mode command waits for the service.</summary>
    internal const int Looks = 120;

    /// <summary>The mode Normal, chosen as on the page; null = it is on and the change has ended, else why not.</summary>
    public async Task<string?> ServiceToNormalAsync(int port, CancellationToken ct)
    {
        var answer = ask(port, "api/modes/select", $$"""{"mode":"{{BuiltInModes.Normal}}"}""");
        for (int left = Looks; ; left--)
        {
            if (answer.Status is not (200 or 202)) return Refusal(answer);
            if (View(answer.Body) is not { } view) return "another program answers on its port";
            if (!view.Pending) return string.Equals(view.Mode, BuiltInModes.Normal, StringComparison.Ordinal) ? null : $"the mode {view.Mode} is on";
            if (left == 0) return "the change did not end within a minute";
            await delay(Pause, ct);
            answer = ask(port, "api/modes", null);
        }
    }

    private static string Refusal(ServiceAnswer answer) => answer.Status switch
    {
        ServiceAnswer.NoService => "it does not listen",
        ServiceAnswer.NoAnswer => "it did not answer",
        _ => string.Create(CultureInfo.InvariantCulture, $"it answered {answer.Status}"),
    };

    private static (bool Pending, string Mode)? View(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return (doc.RootElement.GetProperty("pending").GetBoolean(), doc.RootElement.GetProperty("activeModeId").GetString() ?? "");
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// The flag to normal and what it still owes (the power plan, the GPU limit) paid. Asked as the station does it, so the
    /// command never goes through the service. A dry run changed nothing, so nothing is put back.
    /// </summary>
    public async Task<string?> OffAsync(StationConfig config, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.DryRun) return null;
        var limit = TimeSpan.FromSeconds(config.PowerModeTimeoutSec);
        var r = await commands.RunAsync([.. PowerModeAdapter.LiftArgs, "-Path", config.FlagFile], limit, ct, config.PowerModeEnvironment);
        if (r.TimedOut) return string.Create(CultureInfo.InvariantCulture, $"power-mode off gave no answer in {limit.TotalSeconds} s");
        if (r.ExitCode != 0) return r.Lines.Count > 0 ? r.Lines[^1] : string.Create(CultureInfo.InvariantCulture, $"power-mode off ended with {r.ExitCode}");
        // Exit 0 says the flag is written; a plan or a limit that could not be set "stays owed" in it.
        return r.Lines.FirstOrDefault(l => l.Contains("stays owed", StringComparison.Ordinal));
    }

    /// <summary>The action types whose change a mode other than Normal made and the journal does not show put back; none when it cannot be read.</summary>
    public static IReadOnlyList<string> StillChanged(string dataDir)
    {
        // dryRun: the file is read, never cut or moved
        var records = new ModeJournal(Path.Combine(dataDir, ModeJournal.FileName), dryRun: true).Load().Records;
        return [.. records.Where(r => r.Key.Length > 0).GroupBy(r => r.Key, StringComparer.Ordinal).Select(g => g.Last())
            .Where(r => (r.Kind is JournalKind.Prepared or JournalKind.Applied || r is { Kind: JournalKind.RestoreFailed, Final: false })
                && !string.Equals(r.ModeId, BuiltInModes.Normal, StringComparison.Ordinal))
            .Select(r => r.TypeId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }
}
