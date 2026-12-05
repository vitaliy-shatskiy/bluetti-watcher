using System.Globalization;

namespace BluettiWatcher.Io.Ble;

/// <summary>
/// After a cut open closed what it held (<see cref="BleHandles"/>), Windows should drop the station's link. When
/// <see cref="Polls"/> Bluetooth polls in a row still hang, Windows is asked once per run for the station's link: Connected
/// is one line saying how many device or service objects of the station this process still holds (pending calls and
/// characteristics are not counted); a probe that hung or threw is one line saying the state is unknown.
/// </summary>
internal sealed class BleHeldLink(Action<string> log)
{
    public const int Polls = 2;
    private const string Connected = "Connected";
    /// <summary>The start of a probe's answer when it hung, threw or was not started (<see cref="NativeBleReader"/>).</summary>
    public const string Unknown = "unknown";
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
            // One probe per run, whatever it answers: a hung poll never starts another device lookup of its own.
            if (polls < Polls || _said) return;
            _said = true;
        }
        string? state = await linkState(ct);
        if (state is not null && state.StartsWith(Unknown, StringComparison.Ordinal))
        {
            log(string.Create(CultureInfo.InvariantCulture, $"native BLE: {polls} Bluetooth polls in a row hung, and Windows did not say the station's link state: {state}"));
            return;
        }
        if (!string.Equals(state, Connected, StringComparison.Ordinal)) return;
        int live = liveHandles();
        log(live == 0
            ? string.Create(CultureInfo.InvariantCulture,
                $"native BLE: Windows still reports the station Connected after {polls} hung polls, and this process holds no device or service object of the station")
            : string.Create(CultureInfo.InvariantCulture,
                $"native BLE: Windows still reports the station Connected after {polls} hung polls; this process still holds {live} device or service object(s) of it, held by a running read or a close not yet returned"));
    }
}
