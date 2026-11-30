using System.Text.Json;
using BluettiWatcher.Io;

namespace BluettiWatcher.DtekWatcher;

/// <summary>
/// The page's schedule source, <c>outage-source.json</c> in the data directory: <c>{"url":"https://..."}</c> (design.md §11
/// rule 30). It wins over <c>dtekWatcher.datasetUrl</c> and turns the module on; no file = config.json applies. The app
/// never writes config.json.
/// </summary>
internal static class DtekSourceFile
{
    public const string FileName = "outage-source.json";

    public static string PathOf(string dataDir) => Path.Combine(dataDir, FileName);

    /// <summary>The saved URL; null when there is none, the file is unreadable or the URL fails the page's rules (the reason goes to <paramref name="log"/>).</summary>
    public static string? Read(string dataDir, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(log);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(PathOf(dataDir)));
            var root = doc.RootElement;
            string url = (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("url", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null)?.Trim() ?? "";
            if (url.Length > 0 && DtekConfig.SourceRefusal(url) is null) return url;
            if (url.Length > 0) log($"CONFIG - {FileName} holds no valid https url: dtekWatcher in config.json applies");
            return null;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            log($"CONFIG - {FileName} is unreadable ({e.GetType().Name}): dtekWatcher in config.json applies");
            return null;
        }
    }

    /// <summary>Temp file beside it, then a replace: a crash never leaves half a file. Throws IOException / UnauthorizedAccessException.</summary>
    public static void Write(string dataDir, string url) => AtomicJsonFile.Write(PathOf(dataDir), w =>
    {
        w.WriteStartObject();
        w.WriteString("url", url);
        w.WriteEndObject();
    });

    /// <summary>No override: config.json applies again. Throws IOException / UnauthorizedAccessException.</summary>
    public static void Delete(string dataDir)
    {
        if (File.Exists(PathOf(dataDir))) File.Delete(PathOf(dataDir));
    }
}
