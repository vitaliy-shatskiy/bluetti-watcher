using BluettiWatcher.Decision;

namespace BluettiWatcher.Io;

/// <summary>
/// The reading sources in their order (design.md §4 Reading sources, Cloud fallback): Bluetooth first; when it does not
/// answer, the cloud. Each reading carries its source's id. Which modules are switched on and able to poll is asked at each
/// poll (a switch or the token file may change while the service runs). The check is the decision's own acceptance check
/// (<c>""</c> = accepted): a reading it rejects as incomplete (a model with no mode, a field that did not answer) is read
/// again from the next source, and that reading is used when it passes; otherwise the first reading goes on as it is, so the
/// decision records the miss. The log names the answering source once per change.
/// </summary>
internal sealed class FallbackReader : IStationReader
{
    private readonly IReadOnlyList<SourceModule> _modules;
    private readonly Func<Reading, string>? _check;
    private readonly Action<string>? _log;
    private string? _state = "Bluetooth answers";

    /// <summary>The modules (<see cref="SourceModule.List"/>) walked in their order; <paramref name="check"/> and <paramref name="log"/> as below.</summary>
    public FallbackReader(IReadOnlyList<SourceModule> modules, Func<Reading, string>? check = null, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(modules);
        _modules = [.. modules.OrderBy(m => m.Order)];
        _check = check;
        _log = log;
    }

    /// <summary>Bluetooth, then the cloud: <paramref name="cloudOnly"/> true skips Bluetooth, <paramref name="cloudOn"/> false skips the cloud.</summary>
    public FallbackReader(IStationReader bluetooth, IStationReader? cloud, Func<bool>? cloudOn = null, Func<Reading, string>? check = null, Action<string>? log = null,
        Func<bool>? cloudOnly = null)
        : this(Two(bluetooth, cloud, cloudOn, cloudOnly), check, log)
    {
    }

    private static SourceModule[] Two(IStationReader bluetooth, IStationReader? cloud, Func<bool>? cloudOn, Func<bool>? cloudOnly) => cloud is null
        ? [new(SourceModule.BluetoothId, 1, () => cloudOnly?.Invoke() != true, () => null, bluetooth)]
        : [new(SourceModule.BluetoothId, 1, () => cloudOnly?.Invoke() != true, () => null, bluetooth), new(SourceModule.CloudId, 2, () => cloudOn?.Invoke() != false, () => null, cloud)];

    /// <summary>
    /// Today's rules over any number of sources: the first usable source's reading when the check accepts it; else the next
    /// source's that the check accepts; else the first reading any source gave (the decision records why it is rejected).
    /// </summary>
    public async Task<Reading?> ReadAsync(CancellationToken ct)
    {
        (SourceModule Module, Reading Reading, string Why)? first = null;
        foreach (var m in _modules)
        {
            if (!m.Enabled() || m.Problem() is not null) continue;
            var r = await m.Reader.ReadAsync(ct);
            if (r is null) continue;
            string why = _check?.Invoke(r) ?? "";
            if (why.Length == 0)
            {
                State(first is { } f ? $"{Said(m)} answers: the {Said(f.Module)} reading is {f.Why}" : $"{Said(m)} answers");
                return Mark(m, r);
            }
            first ??= (m, r, why);
        }
        if (first is { } given)
        {
            State($"{Said(given.Module)} answers, though {given.Why}: no other source has a usable reading");
            return Mark(given.Module, given.Reading);
        }
        State("no source answers");
        return null;
    }

    private static string Said(SourceModule m) => string.Equals(m.Id, SourceModule.BluetoothId, StringComparison.Ordinal) ? "Bluetooth" : m.Id;

    /// <summary>A reading carries its source's id; a cloud one keeps the cloud history's mark (design.md §4 AC2b).</summary>
    private static Reading Mark(SourceModule m, Reading r) => string.Equals(r.Source, BluettiCloudReader.HistorySource, StringComparison.Ordinal) ? r : r with { Source = m.Id };

    private void State(string text)
    {
        if (string.Equals(text, _state, StringComparison.Ordinal)) return;
        _state = text;
        _log?.Invoke($"reading source: {text}");
    }
}
