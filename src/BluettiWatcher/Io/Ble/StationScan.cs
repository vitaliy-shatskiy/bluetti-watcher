using System.Globalization;
using ScanAnswer = (System.Collections.Generic.IReadOnlyList<(string Address, string Name, string Model, short Rssi)> Stations, string Radio);

namespace BluettiWatcher.Io.Ble;

/// <summary>
/// The first-run scan (design.md §4 First-run setup, POST /api/setup/scan): <see cref="Duration"/> of advertisements, the
/// stations among them (<see cref="BleModels.IsStation"/>; no other device is listed) and the radio's state. One scan at a
/// time, serialised with the Bluetooth reader (never with the service gate): asked while a read runs it answers at once
/// "busy". Asks while one runs join it; asks within 15 s of a scan that ran with the radio on get its answer (<see cref="SpacedAsk{T}"/>).
/// </summary>
internal sealed class StationScan(IBleConnector connector, NativeBleReader? reader, TimeProvider time, Action<string> log)
{
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(10);
    /// <summary>The answer comes within this, whatever the Bluetooth stack does.</summary>
    public static readonly TimeSpan AnswerWithin = TimeSpan.FromSeconds(12);

    /// <summary>The last answer: the stations found (address AA:BB:CC:DD:EE:FF, local name, model or "", signal dBm) and the radio.</summary>
    private readonly SpacedAsk<ScanAnswer> _asks = new(time, a => !string.Equals(a.Radio, "on", StringComparison.Ordinal));

    /// <summary>The addresses of the last scan that ran, upper case: only one of them may be saved as the station.</summary>
    public IReadOnlySet<string> LastFound =>
        _asks.TryLast(out var last) ? last.Stations.Select(s => s.Address).ToHashSet(StringComparer.OrdinalIgnoreCase) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public Task<ScanAnswer> ScanAsync(CancellationToken ct) => _asks.AskAsync(RunAsync, () => reader?.TryStartScan() != false, ([], "busy"), ct);

    /// <summary>The scan itself, on no request's token: a request that goes away leaves it to answer the others.</summary>
    private async Task<ScanAnswer> RunAsync()
    {
        ScanAnswer answer = ([], "failed");
        try
        {
            var (heard, radio) = await connector.ScanAllAsync(Duration, CancellationToken.None).WaitAsync(AnswerWithin, time);
            // One entry per address over all its packets: a station may put its maker data in the advertisement and its
            // name in the scan response, so any packet recognises it, the last name heard names it, the strongest signal counts.
            var stations = heard.GroupBy(h => h.Address)
                .Where(g => g.Any(h => BleModels.IsStation(h.Name, h.Data)))
                .Select(g => (Address: Address(g.Key), Name: g.LastOrDefault(h => h.Name.Length > 0).Name ?? "", Rssi: g.Max(h => h.Rssi)))
                .Select(s => (s.Address, s.Name, BleModels.ModelOf(s.Name), s.Rssi))
                .OrderByDescending(s => s.Rssi).ToList();
            answer = (stations, radio);
            log(string.Create(CultureInfo.InvariantCulture, $"setup: a scan heard {heard.Count} device(s), {stations.Count} station(s); radio {radio}"));
        }
        // Whatever the Bluetooth stack throws is a failed scan: the next ask must start a new one, never meet this task again.
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log($"setup: the scan failed - {e.GetType().Name}: {e.Message}");
        }
        finally { reader?.EndScan(); }
        return answer;
    }

    /// <summary>AA:BB:CC:DD:EE:FF, as config.json's <c>mac</c> spells it.</summary>
    internal static string Address(ulong address) =>
        string.Join(':', Enumerable.Range(0, 6).Select(i => ((address >> (8 * (5 - i))) & 0xFF).ToString("X2", CultureInfo.InvariantCulture)));
}
