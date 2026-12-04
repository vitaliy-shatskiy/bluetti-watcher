using System.Globalization;

namespace BluettiWatcher.Io.Ble;

/// <summary>
/// The backstop for a Bluetooth link Windows holds open but nobody can use: every open hangs in the GATT setup, Windows
/// reports the station Connected, the station stops advertising, and only a fresh process reads it again. Bluetooth polls
/// whose open hung, in a row for <see cref="Span"/> and at least <see cref="MinPolls"/> of them, while Windows reports the
/// station Connected, restart the service process; a poll that reads, or fails any other way, ends the run (a restart
/// heals neither, nor a station that is off or out of reach). One restart per <see cref="Guard"/>, remembered on disk
/// across the restart, so a link a fresh process does not heal is tried again only after it. A dry run decides and logs only.
/// </summary>
internal sealed class BleHangWatch(string markerPath, bool dryRun, TimeProvider time, Action<string> log, IServiceRestarter restarter)
{
    /// <summary>Five polls at the default 60 s: a hang the open's own retry and the next polls did not clear.</summary>
    public static readonly TimeSpan Span = TimeSpan.FromMinutes(5);
    /// <summary>A run is polls, never one long poll: a slow clock or a paused PC never makes one hang a run.</summary>
    public const int MinPolls = 3;
    public static readonly TimeSpan Guard = TimeSpan.FromMinutes(30);
    /// <summary>The data directory's file holding the last restart's time (ISO 8601).</summary>
    public const string MarkerFile = "bluetooth-restart";
    private const string Connected = "Connected";
    private const string Prefix = "native BLE: ";
    private readonly Lock _lock = new();
    private DateTimeOffset? _since;
    private int _polls;
    /// <summary>This run is done with: restarted, logged as a dry run, or its marker cannot be written. A refusal that can pass (the guard, the link's state) is asked again each poll.</summary>
    private bool _decided;
    /// <summary>The last refusal logged in this run: a repeat is not logged again.</summary>
    private string? _said;

    /// <summary>A Bluetooth poll that read, or failed for a reason a restart does not heal: the run of hung polls ends.</summary>
    public void Ended()
    {
        lock (_lock) (_since, _polls, _decided, _said) = (null, 0, false, null);
    }

    /// <summary>
    /// A Bluetooth poll whose open hung. <paramref name="linkState"/> is what Windows reports for the station's link, asked
    /// only when the run is long enough: the service restarts only for a link Windows reports Connected.
    /// </summary>
    public async Task HungAsync(Func<CancellationToken, Task<string?>> linkState, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        TimeSpan held;
        int polls;
        lock (_lock)
        {
            _since ??= now;
            polls = ++_polls;
            held = now - _since.Value;
            if (_decided || polls < MinPolls || held < Span) return;
        }
        string what = string.Create(CultureInfo.InvariantCulture, $"every Bluetooth open hung for {held.TotalMinutes:0} min ({polls} polls)");
        string? state = await linkState(ct);
        if (!string.Equals(state, Connected, StringComparison.Ordinal))
        {
            Say(what, $"Windows reports the station {state ?? "in no known state"}, not a link this PC holds (a station off or out of reach is not healed by a restart)");
            return;
        }
        what += "; Windows reports the station Connected while no open completes: a radio link held and unusable";
        var last = LastRestart(now, out string? unwritten);
        if (unwritten is not null)
        {
            Decide($"{what}; not restarting: {unwritten}");
            return;
        }
        if (last is { } at && now - at < Guard)
        {
            Say(what, string.Create(CultureInfo.InvariantCulture,
                $"the last restart counted for this was at {TimeZoneInfo.ConvertTime(at, time.LocalTimeZone):dd.MM.yyyy HH:mm}, under {Guard.TotalMinutes:0} min ago"));
            return;
        }
        if (dryRun)
        {
            Decide($"dry run, would restart the service process: {what}");
            return;
        }
        // Written before the restart: a process that cannot write it could restart in a loop.
        if (Remember(now) is { } failed)
        {
            Decide($"{what}; not restarting: {failed}");
            return;
        }
        // A refusal (no new process) leaves the marker: the guard spaces the next try.
        if (restarter.Restart() is { } refused) Say(what, refused);
        else Decide(string.Create(CultureInfo.InvariantCulture, $"{what}; restarting: the logon task BluettiWatcher brings the service back within 5 min (at most once in {Guard.TotalMinutes:0} min)"));
    }

    /// <summary>A refusal that may pass, logged once per run while its reason stays the same (the counts in <paramref name="what"/> grow each poll).</summary>
    private void Say(string what, string why)
    {
        lock (_lock)
        {
            if (string.Equals(why, _said, StringComparison.Ordinal)) return;
            _said = why;
        }
        log($"{Prefix}{what}; not restarting: {why}");
    }

    private void Decide(string text)
    {
        lock (_lock) _decided = true;
        log(Prefix + text);
    }

    /// <summary>
    /// The last restart's time; null when there was none. A marker that is no past time (garbage, unreadable, ahead of the
    /// clock after a clock change) fails closed: it counts as a restart now and is rewritten so, and the guard runs from now.
    /// <paramref name="unwritten"/> says why that rewrite failed.
    /// </summary>
    private DateTimeOffset? LastRestart(DateTimeOffset now, out string? unwritten)
    {
        unwritten = null;
        string text;
        try
        {
            text = File.ReadAllText(markerPath);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            text = "";
        }
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) && at <= now) return at;
        if (!dryRun) unwritten = Remember(now);
        return now;
    }

    /// <summary>Null when the time is on disk, otherwise why not. Written whole or not at all (a temp file moved over it).</summary>
    private string? Remember(DateTimeOffset now)
    {
        string tmp = markerPath + ".tmp";
        try
        {
            File.WriteAllText(tmp, now.ToString("O", CultureInfo.InvariantCulture));
            File.Move(tmp, markerPath, overwrite: true);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"{Path.GetFileName(markerPath)} could not be written ({e.GetType().Name}: {e.Message}), so a restart could loop";
        }
    }
}
