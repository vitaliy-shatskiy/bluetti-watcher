using System.Globalization;

namespace BluettiWatcher.Io.Ble;

/// <summary>
/// The backstop for a Bluetooth link Windows holds open but nobody can use: every open hangs in the GATT setup, Windows
/// reports the station Connected, the station stops advertising, and only a fresh process reads it again. Bluetooth polls
/// whose open hung, in a row for <see cref="Span"/> and at least <see cref="MinPolls"/> of them, restart the service
/// process; a poll that reads, or fails any other way, ends the run (a restart heals neither). One restart per
/// <see cref="Guard"/>, remembered on disk across the restart, so a link a fresh process does not heal never loops.
/// A dry run decides and logs only.
/// </summary>
internal sealed class BleHangWatch(string markerPath, bool dryRun, TimeProvider time, Action<string> log, Func<string?> restart)
{
    /// <summary>Five polls at the default 60 s: a hang the open's own retry and the next polls did not clear.</summary>
    public static readonly TimeSpan Span = TimeSpan.FromMinutes(5);
    /// <summary>A run is polls, never one long poll: a slow clock or a paused PC never makes one hang a run.</summary>
    public const int MinPolls = 3;
    public static readonly TimeSpan Guard = TimeSpan.FromMinutes(30);
    /// <summary>The data directory's file holding the last restart's time (ISO 8601).</summary>
    public const string MarkerFile = "bluetooth-restart";
    private readonly Lock _lock = new();
    private DateTimeOffset? _since;
    private int _polls;
    /// <summary>This run was decided (restarted, refused or logged as a dry run): said once per run.</summary>
    private bool _decided;

    /// <summary>A Bluetooth poll that read, or failed for a reason a restart does not heal: the run of hung polls ends.</summary>
    public void Ended()
    {
        lock (_lock) (_since, _polls, _decided) = (null, 0, false);
    }

    /// <summary>
    /// A Bluetooth poll whose open hung. <paramref name="linkState"/> is what Windows reports for the station's link,
    /// asked only when the run is long enough, so the log names the held-link case.
    /// </summary>
    public async Task HungAsync(Func<Task<string?>> linkState)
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
            _decided = true;
        }
        string state = Held(await linkState());
        string what = string.Create(CultureInfo.InvariantCulture, $"every Bluetooth open hung for {held.TotalMinutes:0} min ({polls} polls){state}");
        if (LastRestart() is { } last && last <= now && now - last < Guard)
        {
            log(string.Create(CultureInfo.InvariantCulture,
                $"native BLE: {what}; not restarting: the service restarted for this at {TimeZoneInfo.ConvertTime(last, time.LocalTimeZone):dd.MM.yyyy HH:mm}, under {Guard.TotalMinutes:0} min ago"));
            return;
        }
        if (dryRun)
        {
            log($"native BLE: dry run, would restart the service process: {what}");
            return;
        }
        // Written before the restart: a process that cannot write it could restart in a loop.
        if (Remember(now) is { } unwritten)
        {
            log($"native BLE: {what}; not restarting: {unwritten}");
            return;
        }
        log(restart() is { } refused
            ? $"native BLE: {what}; not restarting: {refused}"
            : string.Create(CultureInfo.InvariantCulture, $"native BLE: {what}; restarting the service process to drop the link (at most once in {Guard.TotalMinutes:0} min)"));
    }

    private static string Held(string? state) => state switch
    {
        null => "",
        "Connected" => "; Windows reports the station Connected while no open completes: a radio link held and unusable",
        _ => $"; Windows reports the station {state}",
    };

    private DateTimeOffset? LastRestart()
    {
        try
        {
            return DateTimeOffset.TryParse(File.ReadAllText(markerPath), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;   // none yet, or unreadable: a write must still succeed before any restart
        }
    }

    /// <summary>Null when the time is on disk, otherwise why not.</summary>
    private string? Remember(DateTimeOffset now)
    {
        try
        {
            File.WriteAllText(markerPath, now.ToString("O", CultureInfo.InvariantCulture));
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"{Path.GetFileName(markerPath)} could not be written ({e.GetType().Name}: {e.Message}), so a restart could loop";
        }
    }
}
