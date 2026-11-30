using System.Globalization;
using System.Text.Json;
using BluettiWatcher.Decision;

namespace BluettiWatcher.Io;

internal sealed partial class BluettiCloudReader
{
    /// <summary>
    /// design.md §4 AC2: getDeviceLastAlive's flat <c>data</c>, numbers as strings (or numbers, or null). A reading only
    /// when <c>allFieldIsNull</c> is false, <c>batterySoc</c> is a number and <c>timestamp</c> (the station's local
    /// "yyyy-MM-dd HH:mm:ss", read in <paramref name="zone"/>) is at most <paramref name="maxAgeSec"/> off
    /// <paramref name="now"/> either way; else <see cref="NoLiveState"/> with the reason. Powers: grid in = AC in, AC out,
    /// PV in = DC in, DC out; the mode is derived (AC2a) with <c>acSwitch</c> as the AC output's state.
    /// </summary>
    internal static (int? MsgCode, Reading? Reading, string Why) ParseLastAlive(JsonElement root, DateTimeOffset now, TimeZoneInfo zone, int maxAgeSec)
    {
        if (root.ValueKind != JsonValueKind.Object) return (null, null, "the live state answer is not an object");
        if (MsgCode(root) is not { } code) return (null, null, "the live state answer has no msgCode");
        if (code != 0) return (code, null, Invariant($"msgCode {code}"));
        if (!root.TryGetProperty("data", out var d) || d.ValueKind != JsonValueKind.Object) return (code, null, $"{NoLiveState} (no data)");
        if (!d.TryGetProperty("allFieldIsNull", out var allNull) || allNull.ValueKind != JsonValueKind.False)
            return (code, null, $"{NoLiveState} ({NotAllFalseWhy(allNull.ValueKind)})");
        if (Num(d, "batterySoc") is not { } soc) return (code, null, $"{NoLiveState} (no numeric batterySoc)");
        if (LocalInstant(Str(d, "timestamp"), now, zone) is not { } at) return (code, null, $"{NoLiveState} (no readable timestamp)");
        double age = (now - at).TotalSeconds;
        if (maxAgeSec <= 0 || Math.Abs(age) > maxAgeSec)
            return (code, null, Invariant($"{NoLiveState} (timestamp {age:0} s off the clock, cloudLiveMaxAgeSec {maxAgeSec})"));
        double? inAc = Num(d, "powerGridIn"), outAc = Num(d, "powerAcOut");
        // A running station is never at 0 % with nothing flowing: the cloud holds no live state for it.
        if (soc == 0 && (inAc ?? 0) == 0 && (outAc ?? 0) == 0) return (code, null, $"{NoLiveState} (all values zero)");
        return (code, new Reading(soc, inAc, outAc, DerivedMode(inAc, outAc, Num(d, "acSwitch") == 1), Num(d, "powerPvIn"), Num(d, "powerDcOut"), Source: "cloud"), "");
    }

    /// <summary>A number of the live state's <c>data</c>, sent as a string or a number; null when absent, unreadable or not finite.</summary>
    private static double? Num(JsonElement d, string k) =>
        Str(d, k) is { } v && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;

    private static string NotAllFalseWhy(JsonValueKind allNull) => allNull == JsonValueKind.True ? "every field null" : "no allFieldIsNull false";

    /// <summary>
    /// A local "yyyy-MM-dd HH:mm:ss" in <paramref name="zone"/>; in the hour a clock change repeats, the reading of the two
    /// nearer <paramref name="now"/>; a time the zone skips, or unreadable text, is null.
    /// </summary>
    private static DateTimeOffset? LocalInstant(string? text, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local) || zone.IsInvalidTime(local)) return null;
        if (!zone.IsAmbiguousTime(local)) return new DateTimeOffset(local, zone.GetUtcOffset(local));
        return zone.GetAmbiguousTimeOffsets(local).Select(o => new DateTimeOffset(local, o)).MinBy(t => (t - now).Duration());
    }

    private static int? MsgCode(JsonElement root) =>
        root.TryGetProperty("msgCode", out var mc) && Long(mc) is { } l && l is >= int.MinValue and <= int.MaxValue ? (int)l : null;

    /// <summary>The cloud has no output mode: mains in = mains on; no AC in while the AC output is on and feeds a load = the inverter; else unknown.</summary>
    private static string? DerivedMode(double? inAc, double? outAc, bool acOn)
    {
        if (inAc > 0) return "CLOUD_MAINS";
        return inAc == 0 && acOn && outAc > 0 ? "INVERTER_OUTPUT" : null;
    }

    private static string? Str(JsonElement o, string k) => o.TryGetProperty(k, out var v) ? v.ValueKind switch
    {
        JsonValueKind.String => v.GetString(),
        JsonValueKind.Number => v.GetRawText(),
        _ => null,
    } : null;

    private static long? Long(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Number when v.TryGetInt64(out var n) => n,
        JsonValueKind.String when long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => n,
        _ => null,
    };

    private static string Invariant(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
