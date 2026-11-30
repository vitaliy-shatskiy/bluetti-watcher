using System.Text.Json;

namespace BluettiWatcher.Io;

/// <summary>
/// The page's reading-source choice, <c>reading-source.json</c> in the data directory: the switches
/// <c>{"enabled":["bluetooth","cloud"]}</c> or the old single choice <c>{"readingSource":"cloud"}</c>.
/// It wins over the config key from the moment it is saved (no restart); deleting the file returns to the key.
/// </summary>
internal static class ReadingSourceFile
{
    public const string FileName = "reading-source.json";

    public static string PathOf(string dataDir) => Path.Combine(dataDir, FileName);

    /// <summary>auto | bluetooth | cloud, as the API and the files spell them.</summary>
    public static string Name(ReadingSource s) => s switch
    {
        ReadingSource.Bluetooth => "bluetooth",
        ReadingSource.Cloud => "cloud",
        _ => "auto",
    };

    public static ReadingSource? Parse(string? name) => name switch
    {
        "auto" => ReadingSource.Auto,
        "bluetooth" => ReadingSource.Bluetooth,
        "cloud" => ReadingSource.Cloud,
        _ => null,
    };

    /// <summary>The saved single choice (the old file and the old route); null when there is none, the file holds the switches, or it is unreadable.</summary>
    public static ReadingSource? Read(string dataDir, Action<string> log) => ReadChoice(dataDir, log).Single;

    /// <summary>
    /// The saved choice: the switches <c>{"enabled": ["bluetooth", "cloud"]}</c> (the ids switched on, possibly none) or the
    /// old single value; both null when there is none or the file is unreadable (the reason goes to <paramref name="log"/>).
    /// </summary>
    public static (ReadingSource? Single, IReadOnlyList<string>? Enabled) ReadChoice(string dataDir, Action<string> log)
    {
        string path = PathOf(dataDir);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("enabled", out var list) && list.ValueKind == JsonValueKind.Array
                && list.EnumerateArray().All(e => e.ValueKind == JsonValueKind.String))
                return (null, [.. list.EnumerateArray().Select(e => e.GetString()!).Distinct(StringComparer.Ordinal)]);   // a String element is never null
            string? name = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("readingSource", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (Parse(name) is { } s) return (s, null);
            log($"CONFIG - {FileName} holds no valid readingSource (auto, bluetooth or cloud) and no enabled list: the config key applies");
            return (null, null);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return (null, null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            log($"CONFIG - {FileName} is unreadable ({e.GetType().Name}): the config key applies");
            return (null, null);
        }
    }

    /// <summary>The switches: the ids switched on, in polling order. Atomic as <see cref="Write"/>.</summary>
    public static void WriteEnabled(string dataDir, IReadOnlyList<string> enabled) => AtomicJsonFile.Write(PathOf(dataDir), w =>
    {
        w.WriteStartObject();
        w.WriteStartArray("enabled");
        foreach (var id in enabled) w.WriteStringValue(id);
        w.WriteEndArray();
        w.WriteEndObject();
    });

    /// <summary>Temp file beside it, then a replace: a crash never leaves half a file. Throws IOException / UnauthorizedAccessException.</summary>
    public static void Write(string dataDir, ReadingSource s) => AtomicJsonFile.Write(PathOf(dataDir), w =>
    {
        w.WriteStartObject();
        w.WriteString("readingSource", Name(s));
        w.WriteEndObject();
    });
}
