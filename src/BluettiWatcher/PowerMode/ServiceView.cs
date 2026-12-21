using System.Globalization;
using System.Text.Json;

namespace BluettiWatcher.PowerMode;

/// <summary>The part of the service's modes view (GET /api/modes) a command reports from.</summary>
/// <param name="Pending">The change is still running.</param>
/// <param name="Reason">Why the active mode is on, in words.</param>
/// <param name="HeldEco">Eco is picked on the page or in the tray, with no end.</param>
/// <param name="Notes">One line per action of the active mode that is not in force.</param>
internal sealed record ServiceView(bool Pending, string Reason, bool HeldEco, IReadOnlyList<string> Notes)
{
    /// <summary>Nothing was asked, or nothing is known.</summary>
    public static readonly ServiceView None = new(false, "", false, []);

    /// <summary>null = not a modes view.</summary>
    public static ServiceView? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var view = doc.RootElement;
            var selection = view.GetProperty("settings").GetProperty("selection");
            bool held = Is(selection, "kind", "manual") && Is(selection, "manualModeId", "eco") && !selection.TryGetProperty("until", out _);
            var notes = new List<string>();
            foreach (var a in view.GetProperty("actions").EnumerateArray())
            {
                if (a.GetProperty("status").GetString() is not ("failed" or "unsupported" or "relinquished" or "unknown")) continue;
                notes.Add(string.Create(CultureInfo.InvariantCulture, $"note: {a.GetProperty("typeId").GetString()} {a.GetProperty("status").GetString()}: {a.GetProperty("detail").GetString()}"));
            }
            return new(view.GetProperty("pending").GetBoolean(), view.GetProperty("reason").GetString() ?? "", held, notes);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    private static bool Is(JsonElement o, string name, string value) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && string.Equals(v.GetString(), value, StringComparison.Ordinal);
}
