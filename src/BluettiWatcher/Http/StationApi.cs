using System.Globalization;
using System.Reflection;
using System.Text.Json;
using BluettiWatcher.Decision;
using BluettiWatcher.DtekWatcher;
using BluettiWatcher.Io;
using BluettiWatcher.PowerMode;
using BluettiWatcher.Storage;

namespace BluettiWatcher.Http;

/// <summary>
/// The routes (all of them: docs/api.md). GET /, /api/now, /api/history?from&amp;to&amp;step, /api/events?from&amp;to, /api/health;
/// POST /api/mode { "mode": "auto" | "eco" | "max" } behind <see cref="RequestGuard"/>; GET /api/return-plan and, behind the
/// same guard, POST /api/return-plan { "returnPlan": "high" | "balanced" | "previous" }; GET and, behind the guard, PUT
/// /api/settings/notifications and POST /api/settings/notifications/test (<see cref="Tray.NotificationSettingsApi"/>);
/// /api/update (<see cref="Update.UpdateApi"/>).
/// from / to: ISO 8601 or Unix milliseconds; step: seconds (default 60).
/// </summary>
internal sealed partial class StationApi(StationConfig config, StationService service, StationStore store, TimeProvider time, DateTimeOffset startedAt, IDtekWatcher? dtek = null, Action<string>? log = null,
    Func<bool>? bluetoothEncrypted = null, Func<bool>? bluetoothStalled = null, Func<(string Guid, string Name)>? activePlan = null, CloudAccount? cloud = null,
    Func<IReadOnlyList<KeyValuePair<string, string>>>? stationBlocks = null, ModesApi? modes = null, Tray.NotificationSettingsStore? notificationSettings = null,
    Func<Modes.Broker.BrokerStatus>? broker = null, SetupApi? setup = null, Update.UpdateService? updates = null)
{
    private const string ReturnPlanKey = "returnPlan";
    private const string ModePendingKey = "modePending";
    private const string StateKey = "state";
    private const string ProblemKey = "problem";

    /// <summary>Shows one test notification (POST /api/settings/notifications/test); null = no tray icon. Set once at start.</summary>
    public Action? SendTestNotice { get; set; }

    /// <summary>The modes routes; under v2 also the old POST /api/mode. Null = not a modes request.</summary>
    private async Task<HttpResponse?> ModesRouteAsync(HttpRequest r, CancellationToken ct)
    {
        if (modes is not null && string.Equals(r.Path, "/api/mode", StringComparison.Ordinal))
        {
            if (!string.Equals(r.Method, "POST", StringComparison.Ordinal)) return HttpResponse.MethodNotAllowed("POST");
            if (RequestGuard.WriteRefusal(r, config.Port) is { } why) return HttpResponse.Forbidden(why);
            return await modes.LegacyModeAsync(r, ct);
        }
        if (!ModesApi.Owns(r.Path)) return null;
        return modes is null ? HttpResponse.Text(409, "the modes engine is off (config modes.engine is legacy)") : await modes.HandleAsync(r, ct);
    }

    /// <summary>The page, read once; encoded once per coding on first use; a reload with its ETag is a 304.</summary>
    private static readonly Lazy<StaticAsset> Page = new(() =>
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("station.html")
            ?? throw new InvalidOperationException("station.html is not embedded");
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return new StaticAsset(ms.ToArray(), "text/html; charset=utf-8");
    });

    /// <summary>A time people read, in the PC's local zone (the time provider's).</summary>
    private string Clock(DateTimeOffset at) => FlagFileReader.Clock(at, time.LocalTimeZone);

    public async Task<HttpResponse> HandleAsync(HttpRequest r, CancellationToken ct)
    {
        if (!RequestGuard.HostOk(r, config.Port)) return HttpResponse.Forbidden("foreign Host");
        if (await ModesRouteAsync(r, ct) is { } routed) return routed;
        if (await PageChoiceRouteAsync(r, ct) is { } choiceAnswer) return choiceAnswer;
        if (setup is not null && await setup.RouteAsync(r, ct) is { } setupAnswer) return setupAnswer;
        if (await CloudRouteAsync(r, ct) is { } cloudAnswer) return cloudAnswer;
        if (OutageScheduleRoute(r) is { } outageAnswer) return outageAnswer;
        if (CapacityRoute(r) is { } capacityAnswer) return capacityAnswer;
        if (string.Equals(r.Path, Tray.NotificationSettingsApi.Route, StringComparison.Ordinal) && notificationSettings is not null) return Tray.NotificationSettingsApi.Handle(r, notificationSettings, config.Port);
        if (string.Equals(r.Path, Tray.NotificationSettingsApi.TestRoute, StringComparison.Ordinal)) return Tray.NotificationSettingsApi.HandleTest(r, SendTestNotice, config.Port);
        if (updates is not null && Update.UpdateApi.Handle(r, updates, config.Port) is { } updateAnswer) return updateAnswer;
        if (!string.Equals(r.Method, "GET", StringComparison.Ordinal)) return HttpResponse.MethodNotAllowed("GET");
        return await ReadRouteAsync(r, ct);
    }

    /// <summary>POST /api/mode and POST /api/return-plan, both behind the write guard; null = neither.</summary>
    private async Task<HttpResponse?> PageChoiceRouteAsync(HttpRequest r, CancellationToken ct)
    {
        if (string.Equals(r.Path, "/api/mode", StringComparison.Ordinal))
        {
            if (!string.Equals(r.Method, "POST", StringComparison.Ordinal)) return HttpResponse.MethodNotAllowed("POST");
            if (RequestGuard.WriteRefusal(r, config.Port) is { } why) return HttpResponse.Forbidden(why);
            return await ModeAsync(r, ct);
        }
        if (string.Equals(r.Path, "/api/return-plan", StringComparison.Ordinal) && string.Equals(r.Method, "POST", StringComparison.Ordinal))
        {
            if (RequestGuard.WriteRefusal(r, config.Port) is { } why) return HttpResponse.Forbidden(why);
            return SetReturnPlan(r);
        }
        return null;
    }

    /// <summary>The GET routes: the page, /api/now, /api/health, /api/history, /api/events and /api/return-plan; 404 otherwise.</summary>
    private async Task<HttpResponse> ReadRouteAsync(HttpRequest r, CancellationToken ct)
    {
        // /api/now?settle=1: answers once the saved page choice is applied, refused or failed (bounded under the server's 10 s).
        // Both waits count against the time left in the request, so a request that started late still answers in time.
        if (string.Equals(r.Path, "/api/now", StringComparison.Ordinal) && r.Query.TryGetValue("settle", out var settle) && string.Equals(settle, "1", StringComparison.Ordinal))
            await service.WaitModeSettledAsync(Bounded(SettleWait, Left(r) - PlanWait), ct);
        var now = time.GetLocalNow();
        return r.Path switch
        {
            "/" or "/index.html" => Page.Value.Respond(r),
            "/api/now" => HttpResponse.Json(200, Now(now, await ActivePlanAsync(Bounded(PlanWait, Left(r)), ct))),
            "/api/health" => HttpResponse.Json(200, Health(now)),
            "/api/history" => History(r, now),
            "/api/events" => Events(r, now),
            "/api/return-plan" => HttpResponse.Json(200, Write(w => { w.WriteStartObject(); w.WriteString(ReturnPlanKey, ReturnPlanFile.Read(config.FlagFile)); w.WriteEndObject(); })),
            _ => HttpResponse.Text(404, "not found"),
        };
    }

    /// <summary>ISO 8601 or Unix milliseconds; null when absent; throws FormatException when unreadable.</summary>
    internal static DateTimeOffset? ParseTime(IReadOnlyDictionary<string, string> q, string key)
    {
        if (!q.TryGetValue(key, out var v) || v.Length == 0) return null;
        if (long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ms)) return DateTimeOffset.FromUnixTimeMilliseconds(ms);
        if (DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) return at;
        throw new FormatException($"{key} is neither ISO 8601 nor Unix milliseconds");
    }

    private HttpResponse History(HttpRequest r, DateTimeOffset now)
    {
        DateTimeOffset from, to; long step;
        try
        {
            to = ParseTime(r.Query, "to") ?? now;
            from = ParseTime(r.Query, "from") ?? to.AddHours(-26);
            step = r.Query.TryGetValue("step", out var s) ? long.Parse(s, CultureInfo.InvariantCulture) : 60;
        }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentOutOfRangeException) { return HttpResponse.Text(400, e.Message); }
        if (step < 1 || from >= to) return HttpResponse.Text(400, "need from < to and step >= 1");
        // Step 60 or less: each stored row (raw minutes and older 5-minute aggregates) as it is.
        var rows = store.History(from.ToUnixTimeSeconds(), to.ToUnixTimeSeconds() + 1, step <= 60 ? 1 : step);
        return HttpResponse.Json(200, Write(w =>
        {
            w.WriteStartObject();
            w.WriteNumber("step", step);
            w.WriteStartArray("rows");
            foreach (var row in rows) WriteRow(w, row);
            w.WriteEndArray();
            w.WriteEndObject();
        }));
    }

    private HttpResponse Events(HttpRequest r, DateTimeOffset now)
    {
        DateTimeOffset from, to;
        try
        {
            to = ParseTime(r.Query, "to") ?? now;
            from = ParseTime(r.Query, "from") ?? to.AddHours(-26);
        }
        catch (Exception e) when (e is FormatException or ArgumentOutOfRangeException) { return HttpResponse.Text(400, e.Message); }
        var rows = store.Events(from.ToUnixTimeSeconds(), to.ToUnixTimeSeconds() + 1);
        return HttpResponse.Json(200, Write(w =>
        {
            w.WriteStartObject();
            w.WriteStartArray("events");
            foreach (var e in rows)
            {
                w.WriteStartObject();
                w.WriteString("at", Iso(DateTimeOffset.FromUnixTimeSeconds(e.At)));
                w.WriteString("kind", e.Kind);
                w.WriteString("detail", e.Detail);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }));
    }

    private async Task<HttpResponse> ModeAsync(HttpRequest r, CancellationToken ct)
    {
        ManualMode mode;
        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            string? m = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("mode", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            switch (m)
            {
                case "auto": mode = ManualMode.Auto; break;
                case "eco": mode = ManualMode.Eco; break;
                case "max": mode = ManualMode.Max; break;
                default: return HttpResponse.Text(400, "mode must be auto, eco or max");
            }
        }
        catch (JsonException) { return HttpResponse.Text(400, "body must be JSON { \"mode\": \"auto\" | \"eco\" | \"max\" }"); }
        var res = await service.SetModeAsync(mode, ct);
        return HttpResponse.Json(res.Status, Write(w =>
        {
            w.WriteStartObject();
            w.WriteBoolean("ok", res.Ok);
            w.WriteBoolean("accepted", res.Status == 202);
            w.WriteString("manual", res.Manual.ToString().ToLowerInvariant());
            if (res.Pending is { } pending) w.WriteString(ModePendingKey, pending.ToString().ToLowerInvariant()); else w.WriteNull(ModePendingKey);
            w.WriteString("message", res.Message);
            w.WriteString("code", res.Ok ? "" : ModeErrorNote(res.Message)?.Code ?? "");
            w.WriteEndObject();
        }));
    }

    private static string Iso(DateTimeOffset at) => at.ToLocalTime().ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    internal static byte[] Write(Action<Utf8JsonWriter> body)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) body(w);
        return ms.ToArray();
    }

    private static void Num(Utf8JsonWriter w, string name, double? v, int digits = 1)
    {
        if (v is { } x) w.WriteNumber(name, Math.Round(x, digits));
        else w.WriteNull(name);
    }

    private static void WriteRow(Utf8JsonWriter w, HistoryRow row)
    {
        w.WriteStartObject();
        w.WriteString("at", Iso(DateTimeOffset.FromUnixTimeSeconds(row.At)));
        Num(w, "soc", row.Soc);
        Num(w, "inAc", row.InAc);
        Num(w, "inDc", row.InDc);
        Num(w, "outAc", row.OutAc);
        Num(w, "outDc", row.OutDc);
        Num(w, "volt", row.Volt);
        Num(w, "hz", row.Hz, 2);
        if (row.Mains is { } mains) w.WriteBoolean("mains", mains >= 0.5);
        else w.WriteNull("mains");
        w.WriteEndObject();
    }

    private static void Time(Utf8JsonWriter w, string name, DateTimeOffset? at)
    {
        if (at is { } t) w.WriteString(name, Iso(t)); else w.WriteNull(name);
    }

    private static void Strings(Utf8JsonWriter w, string name, IEnumerable<string> values)
    {
        w.WriteStartArray(name);
        foreach (var s in values) w.WriteStringValue(s);
        w.WriteEndArray();
    }
}
