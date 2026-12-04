using System.Globalization;

namespace BluettiWatcher.Io.Ble;

/// <summary>
/// After a cut open closed what it held (<see cref="BleHandles"/>), Windows should drop the station's link. When
/// <see cref="Polls"/> Bluetooth polls in a row still hang and Windows still reports the station Connected, one line per run
/// says who holds the link: another app or the Bluetooth stack when this process holds nothing of the station.
/// </summary>
internal sealed class BleHeldLink(Action<string> log)
{
    public const int Polls = 2;
    private const string Connected = "Connected";
    private readonly Lock _lock = new();
    private int _polls;
    private bool _said;

    /// <summary>A Bluetooth poll that read, or failed without a hang: the run of hung polls ends.</summary>
    public void Ended()
    {
        lock (_lock) (_polls, _said) = (0, false);
    }

    /// <summary>
    /// A Bluetooth poll lost to a hung call. <paramref name="linkState"/> is what Windows reports for the station's link and
    /// <paramref name="liveHandles"/> how many of the station's Bluetooth objects this process still holds.
    /// </summary>
    public async Task HungAsync(Func<CancellationToken, Task<string?>> linkState, Func<int> liveHandles, CancellationToken ct)
    {
        int polls;
        lock (_lock)
        {
            polls = ++_polls;
            if (polls < Polls || _said) return;
        }
        if (!string.Equals(await linkState(ct), Connected, StringComparison.Ordinal)) return;
        int live = liveHandles();
        lock (_lock)
        {
            if (_said) return;
            _said = true;
        }
        log(live == 0
            ? string.Create(CultureInfo.InvariantCulture,
                $"native BLE: Windows still reports the station Connected after {polls} hung polls, and this process holds no reference to it (every Bluetooth object of the station closed): another app or the Bluetooth stack holds the link")
            : string.Create(CultureInfo.InvariantCulture,
                $"native BLE: Windows still reports the station Connected after {polls} hung polls; this process still holds {live} Bluetooth object(s) of it (a close that has not returned)"));
    }
}
