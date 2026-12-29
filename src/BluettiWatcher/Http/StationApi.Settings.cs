using System.Text.Json;
using BluettiWatcher.DtekWatcher;
using BluettiWatcher.Io;

namespace BluettiWatcher.Http;

internal sealed partial class StationApi
{
    private const string OutageRoute = "/api/settings/outage-schedule";
    private const string CapacityRoutePath = "/api/settings/capacity";

    /// <summary>
    /// The page's battery capacity override: GET answers <c>{ capacityWh, effectiveCapacityWh, source, modelCapacityWh }</c>;
    /// behind <see cref="RequestGuard"/> PUT <c>{ "capacityWh": int | null }</c> saves or clears <c>capacity.json</c>
    /// (400 / 500 <c>{ code, text }</c>). Null = not this route.
    /// </summary>
    private HttpResponse? CapacityRoute(HttpRequest r)
    {
        if (!string.Equals(r.Path, CapacityRoutePath, StringComparison.Ordinal)) return null;
        if (r.Method is not ("GET" or "PUT")) return HttpResponse.MethodNotAllowed("GET or PUT");
        if (string.Equals(r.Method, "GET", StringComparison.Ordinal)) return HttpResponse.Json(200, CapacityJson());
        if (RequestGuard.WriteRefusal(r, config.Port) is { } why) return HttpResponse.Forbidden(why);
        return SaveCapacity(r.Body);
    }

    private HttpResponse SaveCapacity(byte[] body)
    {
        if (!TryParseCapacity(body, out int? value))
            return SetupApi.Refuse(400, PageCodes.CapacityBody, "body must be JSON { \"capacityWh\": <integer or null> }");
        if (value is { } v and (< StationCapacities.MinWh or > StationCapacities.MaxWh))
            return SetupApi.Refuse(400, PageCodes.CapacityRange, $"battery capacity must be between {StationCapacities.MinWh} and {StationCapacities.MaxWh} Wh");
        try
        {
            config.SaveCapacity(() => { if (value is { } wh) CapacityFile.Write(config.DataDir, wh); else CapacityFile.Delete(config.DataDir); }, value);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return SetupApi.Refuse(500, PageCodes.CapacitySave, $"{CapacityFile.FileName} could not be saved ({e.GetType().Name}); nothing changed");
        }
        SyncRuntimeCapacity();   // the capacity is saved already: a store failure here is logged and tried again at the next /api/now
        log?.Invoke(value is { } saved
            ? $"settings: battery capacity set to {saved} Wh on the page"
            : $"settings: battery capacity override cleared on the page; effective {(config.EffectiveCapacityWh is { } eff ? $"{eff} Wh" : "unknown")}");
        return HttpResponse.Json(200, CapacityJson());
    }

    private static bool TryParseCapacity(byte[] body, out int? value)
    {
        value = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("capacityWh", out var prop))
                return false;
            if (prop.ValueKind == JsonValueKind.Null) return true;
            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out int wh))
            {
                value = wh;
                return true;
            }
            return false;
        }
        catch (JsonException) { return false; }
    }

    private byte[] CapacityJson() => Write(w =>
    {
        w.WriteStartObject();
        if (config.PageCapacityWh is { } p) w.WriteNumber("capacityWh", p); else w.WriteNull("capacityWh");
        if (config.EffectiveCapacityWh is { } e) w.WriteNumber("effectiveCapacityWh", e); else w.WriteNull("effectiveCapacityWh");
        w.WriteString("source", config.CapacitySource);
        if (config.ModelCapacityWh is { } m) w.WriteNumber("modelCapacityWh", m); else w.WriteNull("modelCapacityWh");
        w.WriteEndObject();
    });

    /// <summary>
    /// The page's schedule source (design.md §11 rules 30, 31): GET answers <c>{ url, effectiveUrl, enabled, triedAt, error }</c>
    /// with the module on or off; behind <see cref="RequestGuard"/> PUT <c>{ "url" }</c> saves it ("" = config.json again;
    /// 400 / 500 <c>{ code, text }</c>) and POST <c>/refresh</c> asks for a dataset read (202). Null = not one of these routes.
    /// </summary>
    private HttpResponse? OutageScheduleRoute(HttpRequest r)
    {
        bool refresh = string.Equals(r.Path, OutageRoute + "/refresh", StringComparison.Ordinal);
        if (!string.Equals(r.Path, OutageRoute, StringComparison.Ordinal) && !refresh) return null;
        if (dtek is null) return HttpResponse.Text(404, "not found");
        if (refresh ? !string.Equals(r.Method, "POST", StringComparison.Ordinal) : r.Method is not ("GET" or "PUT")) return HttpResponse.MethodNotAllowed(refresh ? "POST" : "GET or PUT");
        if (string.Equals(r.Method, "GET", StringComparison.Ordinal)) return HttpResponse.Json(200, OutageJson());
        if (RequestGuard.WriteRefusal(r, config.Port) is { } why) return HttpResponse.Forbidden(why);
        if (refresh)
        {
            dtek.Refresh();
            return HttpResponse.Json(202, """{"accepted":true}"""u8.ToArray());
        }
        return SaveOutageSource(dtek, r.Body);
    }

    /// <summary>PUT { "url" }: the schedule source saved ("" = config.json again); 400 / 500 { code, text } when refused.</summary>
    private HttpResponse SaveOutageSource(IDtekWatcher watcher, byte[] body)
    {
        string? url;
        try
        {
            using var doc = JsonDocument.Parse(body);
            url = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("url", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (JsonException) { url = null; }
        var refusal = url is null ? new PageNote(PageCodes.OutageUrlBody, "body must be JSON { \"url\": \"<https address or empty>\" }") : watcher.SetSource(url);
        if (refusal is null) return HttpResponse.Json(200, OutageJson());
        return HttpResponse.Json(string.Equals(refusal.Code, PageCodes.OutageUrlSave, StringComparison.Ordinal) ? 500 : 400, Write(w =>
        {
            w.WriteStartObject();
            w.WriteString("code", refusal.Code);
            w.WriteString("text", refusal.Text);
            w.WriteEndObject();
        }));
    }

    private byte[] OutageJson()
    {
        var s = dtek!.SourceView();
        return Write(w =>
        {
            w.WriteStartObject();
            w.WriteString("url", s.Url);
            w.WriteString("effectiveUrl", s.EffectiveUrl);
            w.WriteBoolean("enabled", s.Enabled);
            Time(w, "triedAt", s.TriedAt);
            w.WriteString("error", s.Error);
            w.WriteEndObject();
        });
    }
    /// <summary>
    /// The reading source and the cloud account (design.md §4): GET /api/cloud; behind
    /// <see cref="RequestGuard"/> POST /api/reading-source { "readingSource": "auto" | "bluetooth" | "cloud" },
    /// POST /api/cloud/sign-in (answers the authorize address the page opens) and POST /api/cloud/sign-out.
    /// Null = not one of these routes.
    /// </summary>
    private async Task<HttpResponse?> CloudRouteAsync(HttpRequest r, CancellationToken ct)
    {
        bool get = string.Equals(r.Path, "/api/cloud", StringComparison.Ordinal);
        if (!get && r.Path is not ("/api/reading-source" or "/api/cloud/sign-in" or "/api/cloud/sign-out")) return null;
        if (get != string.Equals(r.Method, "GET", StringComparison.Ordinal)) return HttpResponse.MethodNotAllowed(get ? "GET" : "POST");
        if (cloud is null) return HttpResponse.Text(404, "not found");
        if (get) return HttpResponse.Json(200, Write(w => CloudJson(w, null)));
        if (RequestGuard.WriteRefusal(r, config.Port) is { } why) return HttpResponse.Forbidden(why);
        switch (r.Path)
        {
            case "/api/reading-source":
                return SetReadingSource(cloud, r.Body);
            case "/api/cloud/sign-in":
                return await SignInAsync(cloud, ct);
            default:
                var (outStatus, outError) = await cloud.SignOutAsync(ct);
                return outStatus == 200 ? HttpResponse.Json(200, Write(w => CloudJson(w, null))) : HttpResponse.Text(outStatus, outError);
        }
    }

    /// <summary>POST /api/reading-source { "readingSource" }: the page's source saved; "config" clears the page's choice.</summary>
    private HttpResponse SetReadingSource(CloudAccount account, byte[] body)
    {
        string? name;
        try
        {
            using var doc = JsonDocument.Parse(body);
            name = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("readingSource", out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() : null;
        }
        catch (JsonException) { name = null; }
        // "config" clears the page's choice: the config key applies again.
        var source = ReadingSourceFile.Parse(name);
        if (source is null && !string.Equals(name, "config", StringComparison.Ordinal)) return HttpResponse.Text(400, "body must be JSON { \"readingSource\": \"auto\" | \"bluetooth\" | \"cloud\" | \"config\" }");
        var (status, error) = account.SetSource(source);
        return status == 200 ? HttpResponse.Json(200, Write(w => CloudJson(w, null))) : HttpResponse.Text(status, error);
    }

    /// <summary>POST /api/cloud/sign-in: 202 with the authorize address the page opens, 502 when the sign-in did not start.</summary>
    private async Task<HttpResponse> SignInAsync(CloudAccount account, CancellationToken ct)
    {
        var (url, failed) = await account.StartSignInAsync(ct);
        // The address carries the login's one-time state: it goes to this page only, never to a log.
        if (url is not null) return HttpResponse.Json(202, Write(w => CloudJson(w, url)));
        return HttpResponse.Text(502, failed.Length > 0 ? failed : "the sign-in did not start");
    }

    /// <summary>{ readingSource, readingSourceFrom, cloud: { state, detail, at }, signIn: { state, message, at }, authorizeUrl? }.</summary>
    private void CloudJson(Utf8JsonWriter w, Uri? authorize)
    {
        w.WriteStartObject();
        w.WriteString("readingSource", config.SourceName);
        w.WriteString("readingSourceFrom", ReadingSourceFrom());
        CloudState(w);
        var s = cloud!.SignIn;
        w.WriteStartObject("signIn");
        w.WriteString(StateKey, s.State);
        w.WriteString("message", s.Message);
        if (s.At is { } at) w.WriteString("at", Iso(at)); else w.WriteNull("at");
        w.WriteEndObject();
        if (authorize is not null) w.WriteString("authorizeUrl", authorize.AbsoluteUri);
        w.WriteEndObject();
    }

    /// <summary>"cloud": { state, detail, at } (<see cref="BluettiCloudReader.Status"/>); without the cloud account, from the config alone.</summary>
    private void CloudState(Utf8JsonWriter w)
    {
        var c = cloud?.Status() ?? new CloudStatus(ConfigCloudState(), "", null);
        w.WriteStartObject("cloud");
        w.WriteString(StateKey, c.State);
        w.WriteString("detail", c.Detail);
        if (c.At is { } at) w.WriteString("at", Iso(at)); else w.WriteNull("at");
        if (c.Until is { } until) w.WriteString("until", Iso(until)); else w.WriteNull("until");
        w.WriteEndObject();
    }

    /// <summary>Where the reading source comes from: the page's choice, the config's keys, or the default.</summary>
    private string ReadingSourceFrom()
    {
        if (config.PageSource is not null || config.PageEnabled is not null) return "page";
        return config.ReadingSource is not null || config.CloudEnabled == false ? "config" : "default";
    }

    /// <summary>The cloud's state from the config alone: off, ok (a token file) or signed-out.</summary>
    private string ConfigCloudState()
    {
        if (!config.CloudOn) return "off";
        return File.Exists(config.CloudTokenFile) ? "ok" : "signed-out";
    }
}
