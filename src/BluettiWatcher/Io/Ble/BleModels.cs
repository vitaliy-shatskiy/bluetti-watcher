using System.Diagnostics.CodeAnalysis;

namespace BluettiWatcher.Io.Ble;

/// <summary>The models the native reader reads: the library's IoT V1 table, then its V2 table (unencrypted only).</summary>
internal static class BleModels
{
    private static readonly Dictionary<string, BleModel> ByType = Build();

    /// <summary>Every model name, V1 then V2, as the library's DEVICES keys (case-sensitive).</summary>
    public static IReadOnlyList<string> Names { get; } = [.. V1Models.All.Keys, .. V2Models.All.Keys];

    public static bool TryGet(string? type, [NotNullWhen(true)] out BleModel? model)
    {
        model = null;
        return type is not null && ByType.TryGetValue(type, out model);
    }

    /// <summary>The bytes "BLUETTI" a station's manufacturer data holds (live probe 27.11.2026: id 19522).</summary>
    private static ReadOnlySpan<byte> Maker => "BLUETTI"u8;

    /// <summary>
    /// An advertisement is a station's (design.md §4 First-run setup): a local name that is a known model name followed by
    /// digits (<c>AC200PL2438…</c>), or manufacturer data holding <c>BLUETTI</c>.
    /// </summary>
    public static bool IsStation(string? localName, IEnumerable<byte[]> manufacturerData)
    {
        ArgumentNullException.ThrowIfNull(manufacturerData);
        string model = ModelOf(localName);
        if (model.Length > 0 && localName!.Length > model.Length && !localName.AsSpan(model.Length).ContainsAnyExceptInRange('0', '9')) return true;
        return manufacturerData.Any(d => d.AsSpan().IndexOf(Maker) >= 0);
    }

    /// <summary>The longest known model name <paramref name="localName"/> starts with; "" when none (the user picks the model).</summary>
    public static string ModelOf(string? localName) =>
        localName is null ? "" : Names.Where(n => localName.StartsWith(n, StringComparison.Ordinal)).OrderByDescending(n => n.Length).FirstOrDefault() ?? "";

    private static Dictionary<string, BleModel> Build()
    {
        var all = new Dictionary<string, BleModel>(StringComparer.Ordinal);
        foreach (var (type, map) in V1Models.All)
        {
            var fields = V1Models.ReadingFields(map);
            all.Add(type, new(type, 1, V1Models.Plan(fields), [.. fields.Select(f => new RegisterRange(f.Address, f.Size))], (s, b) => V1Models.Decode(map, s, b),
                fields.Any(f => string.Equals(f.Name, "AC_INPUT_POWER", StringComparison.Ordinal)), fields.Any(f => string.Equals(f.Name, "AC_OUTPUT_MODE", StringComparison.Ordinal))));
        }
        foreach (var (type, map) in V2Models.All)
        {
            var fields = V2Models.ReadingFields(map);
            all.Add(type, new(type, 2, V2Models.Plan(fields), [.. fields.Select(f => new RegisterRange(f.Address, f.Size))], (s, b) => V2Models.Decode(map, s, b),
                fields.Any(f => string.Equals(f.Name, "AC_INPUT_POWER", StringComparison.Ordinal)), fields.Any(f => string.Equals(f.Name, "AC_OUTPUT_MODE", StringComparison.Ordinal))));
        }
        return all;
    }
}
