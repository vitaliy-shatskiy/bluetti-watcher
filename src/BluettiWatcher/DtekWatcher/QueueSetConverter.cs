using System.Text.Json;
using System.Text.Json.Serialization;

namespace BluettiWatcher.DtekWatcher;

/// <summary>
/// <c>dtekWatcher.group</c>: a string as it is, an array of strings joined with <see cref="DtekTime.SetJoin"/> (blanks and
/// repeats dropped), null as null. Any other value (a number, an object, a null or a number in the array) reads as
/// <see cref="Unreadable"/>: the module is off with the reason (design.md §11 rule 8), the service runs on.
/// </summary>
internal sealed class QueueSetConverter : JsonConverter<string?>
{
    /// <summary>A group value that is no queue name and no array of them; <see cref="DtekConfig.Problem"/> names it.</summary>
    public const string Unreadable = "\u0001unreadable";

    public override bool HandleNull => true;

    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null: return null;
            case JsonTokenType.String: return reader.GetString();
            case JsonTokenType.StartArray: return ReadSet(ref reader);
            default:
                reader.Skip();
                return Unreadable;
        }
    }

    /// <summary>An array of queue names: joined, null when it names none, <see cref="Unreadable"/> when an element is no string.</summary>
    private static string? ReadSet(ref Utf8JsonReader reader)
    {
        var names = new List<string>();
        bool sound = true;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType != JsonTokenType.String)
            {
                sound = false;
                reader.Skip();   // a nested array or object is passed over whole
                continue;
            }
            if (reader.GetString() is { } name && !string.IsNullOrWhiteSpace(name) && !names.Contains(name.Trim(), StringComparer.Ordinal)) names.Add(name.Trim());
        }
        if (!sound) return Unreadable;
        return names.Count == 0 ? null : string.Join(DtekTime.SetJoin, names);
    }

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (value is null) { writer.WriteNullValue(); return; }
        var members = DtekTime.Members(value);
        if (members.Count < 2) { writer.WriteStringValue(value); return; }
        writer.WriteStartArray();
        foreach (var m in members) writer.WriteStringValue(m);
        writer.WriteEndArray();
    }
}
