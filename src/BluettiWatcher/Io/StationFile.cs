using System.Text.Json;

namespace BluettiWatcher.Io;

/// <summary>
/// The station picked on the page, <c>station.json</c> in the data directory: <c>{"address":"AA:BB:CC:DD:EE:FF","model":"AC200PL"}</c>.
/// It wins over config.json's <c>mac</c> and <c>type</c> from the moment it is saved; deleting it returns to them.
/// </summary>
internal static class StationFile
{
    public const string FileName = "station.json";

    public static string PathOf(string dataDir) => Path.Combine(dataDir, FileName);

    /// <summary>The saved station; null when there is none or the file is unreadable (the reason goes to <paramref name="log"/>).</summary>
    public static StationIdentity? Read(string dataDir, Action<string> log)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(PathOf(dataDir)));
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("address", out var a) && a.ValueKind == JsonValueKind.String && a.GetString() is { } address
                && root.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String && m.GetString() is { Length: > 0 } model)
                return new StationIdentity(address, model);   // an empty address: a station picked from the cloud account
            log($"CONFIG - {FileName} holds no model or no address key: config.json's mac and type apply");
            return null;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            log($"CONFIG - {FileName} is unreadable ({e.GetType().Name}): config.json's mac and type apply");
            return null;
        }
    }

    /// <summary>Temp file beside it, then a replace. Throws IOException / UnauthorizedAccessException.</summary>
    public static void Write(string dataDir, StationIdentity station)
    {
        ArgumentNullException.ThrowIfNull(station);
        AtomicJsonFile.Write(PathOf(dataDir), w =>
        {
            w.WriteStartObject();
            w.WriteString("address", station.Address);
            w.WriteString("model", station.Model);
            w.WriteEndObject();
        });
    }
}
