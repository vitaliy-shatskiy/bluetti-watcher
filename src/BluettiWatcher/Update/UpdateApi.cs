using System.Text.Json;
using BluettiWatcher.Http;

namespace BluettiWatcher.Update;

/// <summary>
/// GET /api/update: the program's own update and the admin broker's. Behind <see cref="RequestGuard.WriteRefusal"/>: PUT with
/// <c>{ "auto": bool }</c>, the automatic switch; POST /api/update/install and /api/update/broker, answered 202 at once, the
/// work goes on in the service. Each answers the whole state, a refusal 409 <c>{ "code", "message" }</c>.
/// </summary>
internal static class UpdateApi
{
    public const string Route = "/api/update";
    public const string InstallRoute = Route + "/install";
    public const string BrokerRoute = Route + "/broker";

    /// <summary>Null = not one of these routes.</summary>
    public static HttpResponse? Handle(HttpRequest r, UpdateService updates, int port)
    {
        ArgumentNullException.ThrowIfNull(r);
        ArgumentNullException.ThrowIfNull(updates);
        if (string.Equals(r.Path, Route, StringComparison.Ordinal))
        {
            if (string.Equals(r.Method, "GET", StringComparison.Ordinal)) return HttpResponse.Json(200, ToJson(updates.Now()));
            if (!string.Equals(r.Method, "PUT", StringComparison.Ordinal)) return HttpResponse.MethodNotAllowed("GET or PUT");
            if (RequestGuard.WriteRefusal(r, port) is { } why) return HttpResponse.Forbidden(why);
            return ReadAuto(r.Body) is { } on ? Answer(updates.SetAuto(on), updates, 200) : HttpResponse.Text(400, "body must be JSON { \"auto\": true | false }");
        }
        bool install = string.Equals(r.Path, InstallRoute, StringComparison.Ordinal);
        if (!install && !string.Equals(r.Path, BrokerRoute, StringComparison.Ordinal)) return null;
        if (!string.Equals(r.Method, "POST", StringComparison.Ordinal)) return HttpResponse.MethodNotAllowed("POST");
        if (RequestGuard.WriteRefusal(r, port) is { } refusal) return HttpResponse.Forbidden(refusal);
        return Answer(install ? updates.PressInstall() : updates.PressBroker(), updates, 202);
    }

    private static HttpResponse Answer(PageNote? refused, UpdateService updates, int done) => refused is null
        ? HttpResponse.Json(done, ToJson(updates.Now()))
        : HttpResponse.Json(409, Write(w =>
        {
            w.WriteStartObject();
            w.WriteString("code", refused.Code);
            w.WriteString("message", refused.Text);
            w.WriteEndObject();
        }));

    private static bool? ReadAuto(byte[] body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("auto", out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? v.GetBoolean()
                : null;
        }
        catch (JsonException) { return null; }
    }

    internal static byte[] ToJson(UpdateService.View v)
    {
        ArgumentNullException.ThrowIfNull(v);
        return Write(w =>
        {
            w.WriteStartObject();
            w.WriteString("current", v.Current);
            w.WriteString("latest", v.Latest);
            w.WriteString("state", v.State);
            w.WriteBoolean("auto", v.Auto);
            if (v.CheckedAt is { } at) w.WriteString("checkedAt", at); else w.WriteNull("checkedAt");
            w.WriteString("notesUrl", v.NotesUrl?.AbsoluteUri);
            w.WriteBoolean("canInstall", v.CanInstall);
            Problem(w, v.Problem);
            w.WriteStartObject("broker");
            w.WriteString("state", v.Broker.State);
            w.WriteString("version", v.Broker.Version);
            Problem(w, v.Broker.Problem);
            w.WriteEndObject();
            w.WriteEndObject();
        });
    }

    private static void Problem(Utf8JsonWriter w, PageNote? problem)
    {
        if (problem is null)
        {
            w.WriteNull("problem");
            return;
        }
        w.WriteStartObject("problem");
        w.WriteString("code", problem.Code);
        w.WriteString("text", problem.Text);
        w.WriteStartArray("args");
        foreach (string a in problem.Args) w.WriteStringValue(a);
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static byte[] Write(Action<Utf8JsonWriter> body)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) body(w);
        return ms.ToArray();
    }
}
