using System.Globalization;
using System.Text.Json;

namespace BluettiWatcher.Update;

/// <summary>What a release's signature covers: its version, its zip (name, bytes, SHA-256 in lower-case hex) and when it was signed.</summary>
internal sealed record ReleaseManifest(Version Version, string File, long Size, string Sha256, DateTimeOffset SignedAt)
{
    /// <summary>A larger zip is refused.</summary>
    public const long MaxSize = 64L * 1024 * 1024;
    private const int MaxFileName = 100;

    /// <summary>The signed text as a manifest; null when a field is missing or holds what no release has.</summary>
    public static ReleaseManifest? Parse(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (ReadVersion(Text(root, "version")) is not { } version || Text(root, "file") is not { } file || !IsZipName(file)) return null;
            if (!root.TryGetProperty("size", out var s) || s.ValueKind != JsonValueKind.Number || !s.TryGetInt64(out long size) || size is <= 0 or > MaxSize) return null;
            if (Text(root, "sha256") is not { Length: 64 } hash || !hash.All(char.IsAsciiHexDigit)) return null;
            // A time without an offset is UTC, never this PC's zone.
            if (!DateTimeOffset.TryParse(Text(root, "signedAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var signedAt)) return null;
            return new ReleaseManifest(version, file, size, hash.ToLowerInvariant(), signedAt);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }   // the second: a string that is no valid text
    }

    /// <summary>X.Y.Z of any version: an assembly's 2.2.0.0 is the release 2.2.0, yet compares higher.</summary>
    public static Version Plain(Version v)
    {
        ArgumentNullException.ThrowIfNull(v);
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    /// <summary>X.Y.Z exactly as the tags have it; null for any other spelling.</summary>
    private static Version? ReadVersion(string? text) =>
        Version.TryParse(text, out var v) && v is { Build: >= 0, Revision: < 0 } && string.Equals(v.ToString(), text, StringComparison.Ordinal) ? v : null;

    private static string? Text(JsonElement root, string name) => root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    /// <summary>The name goes into an address and a path: letters, digits, dot, hyphen and underscore, a letter or digit first.</summary>
    private static bool IsZipName(string name) =>
        name.Length is > 0 and <= MaxFileName && char.IsAsciiLetterOrDigit(name[0]) && name.EndsWith(".zip", StringComparison.Ordinal)
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');
}
