using System.Text.Json;

namespace BluettiWatcher.Io;

/// <summary>Fields of a JSON object somebody else wrote.</summary>
internal static class JsonFields
{
    /// <summary>The string under that name; null when it is missing or no string.</summary>
    public static string? Text(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
