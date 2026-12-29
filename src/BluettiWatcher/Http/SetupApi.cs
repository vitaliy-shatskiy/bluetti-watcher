using System.Text.Json;
using System.Globalization;
using BluettiWatcher.Io;
using BluettiWatcher.Io.Ble;
using BluettiWatcher.Storage;

namespace BluettiWatcher.Http;

/// <summary>
/// The reading-source switches and the first-run setup (docs/api.md): GET /api/reading-sources and, behind
/// <see cref="RequestGuard"/>, PUT /api/reading-sources/{id} { "enabled": bool }; GET /api/setup/models and, behind the
/// guard, POST /api/setup/scan and /api/setup/cloud-devices, PUT /api/setup/station { "address", "model" } and DELETE /api/setup/station. A refusal is
/// 400 { code, text } with a code of <see cref="PageCodes.SetupRefusals"/>; nothing is saved then.
/// </summary>
internal sealed class SetupApi(StationConfig config, StationService service, IReadOnlyList<SourceModule> sources, Action<string> log,
    StationScan? scan = null, StationStore? store = null, NativeBleReader? bluetooth = null, BluettiCloudReader? cloud = null)
{
    private const string SourcesRoute = "/api/reading-sources";
    private const string StationRoute = "/api/setup/station";


    /// <summary>The answer for one of these routes; null = not one of them.</summary>
    public async Task<HttpResponse?> RouteAsync(HttpRequest r, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(r);
        return await SourcesRouteAsync(r, ct) ?? await FirstRunRouteAsync(r, ct) ?? StationRouteAnswer(r);
    }

    /// <summary>GET /api/reading-sources and PUT /api/reading-sources/{id}; null = neither.</summary>
    private async Task<HttpResponse?> SourcesRouteAsync(HttpRequest r, CancellationToken ct)
    {
        if (string.Equals(r.Path, SourcesRoute, StringComparison.Ordinal))
            return string.Equals(r.Method, "GET", StringComparison.Ordinal) ? HttpResponse.Json(200, SourcesJson()) : HttpResponse.MethodNotAllowed("GET");
        if (!r.Path.StartsWith(SourcesRoute + "/", StringComparison.Ordinal)) return null;
        if (!string.Equals(r.Method, "PUT", StringComparison.Ordinal)) return HttpResponse.MethodNotAllowed("PUT");
        if (RequestGuard.WriteRefusal(r, config.Port) is { } why) return HttpResponse.Forbidden(why);
        return await SwitchAsync(r.Path[(SourcesRoute.Length + 1)..], r.Body, ct);
    }

    /// <summary>GET /api/setup/models, POST /api/setup/scan and POST /api/setup/cloud-devices; null = none of them.</summary>
    private async Task<HttpResponse?> FirstRunRouteAsync(HttpRequest r, CancellationToken ct)
    {
        if (string.Equals(r.Path, "/api/setup/models", StringComparison.Ordinal))
            return string.Equals(r.Method, "GET", StringComparison.Ordinal) ? HttpResponse.Json(200, ModelsJson()) : HttpResponse.MethodNotAllowed("GET");
        if (string.Equals(r.Path, "/api/setup/scan", StringComparison.Ordinal))
        {
            if (!string.Equals(r.Method, "POST", StringComparison.Ordinal)) return HttpResponse.MethodNotAllowed("POST");
            if (RequestGuard.WriteRefusal(r, config.Port) is { } why) return HttpResponse.Forbidden(why);
            return await ScanAsync(ct);
        }
        if (string.Equals(r.Path, "/api/setup/cloud-devices", StringComparison.Ordinal))
        {
            if (!string.Equals(r.Method, "POST", StringComparison.Ordinal)) return HttpResponse.MethodNotAllowed("POST");
            if (RequestGuard.WriteRefusal(r, config.Port) is { } why) return HttpResponse.Forbidden(why);
            return await CloudDevicesAsync(ct);
        }
        return null;
    }

    /// <summary>PUT and DELETE /api/setup/station; null = another route.</summary>
    private HttpResponse? StationRouteAnswer(HttpRequest r)
    {
        if (!string.Equals(r.Path, StationRoute, StringComparison.Ordinal)) return null;
        if (r.Method is not ("PUT" or "DELETE")) return HttpResponse.MethodNotAllowed("PUT or DELETE");
        if (RequestGuard.WriteRefusal(r, config.Port) is { } why) return HttpResponse.Forbidden(why);
        return string.Equals(r.Method, "PUT", StringComparison.Ordinal) ? SaveStation(r.Body) : DeleteStation();
    }

    /// <summary>["model", ...]: the models the Bluetooth tables know.</summary>
    private static byte[] ModelsJson() => Write(w =>
    {
        w.WriteStartArray();
        foreach (var n in BleModels.Names) w.WriteStringValue(n);
        w.WriteEndArray();
    });

    /// <summary>{ stations: [{ address, name, model, rssi }], radio }; no scan wired = radio none.</summary>
    private async Task<HttpResponse> ScanAsync(CancellationToken ct)
    {
        var (stations, radio) = scan is null ? ([], "none") : await scan.ScanAsync(ct);
        return HttpResponse.Json(200, Write(w =>
        {
            w.WriteStartObject();
            w.WriteStartArray("stations");
            foreach (var s in stations)
            {
                w.WriteStartObject();
                w.WriteString("address", s.Address);
                w.WriteString("name", s.Name);
                w.WriteString("model", s.Model);
                w.WriteNumber("rssi", s.Rssi);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteString("radio", radio);
            w.WriteEndObject();
        }));
    }

    /// <summary>{ models, state }: the cloud account's models for the setup card; no cloud wired = signed-out. A failure is logged, never thrown.</summary>
    private async Task<HttpResponse> CloudDevicesAsync(CancellationToken ct)
    {
        var list = cloud is null ? new CloudModels([], "signed-out", "") : await cloud.ModelsAsync(ct);
        if (string.Equals(list.State, "failed", StringComparison.Ordinal)) log($"setup: the cloud's device list failed - {list.Why}");
        return HttpResponse.Json(200, Write(w =>
        {
            w.WriteStartObject();
            w.WriteStartArray("models");
            foreach (string m in list.Models) w.WriteStringValue(m);
            w.WriteEndArray();
            w.WriteString("state", list.State);
            w.WriteEndObject();
        }));
    }

    /// <summary>A station of the last scan with a known model: station.json first, then the identity and the generation; the old station's state goes.</summary>
    private HttpResponse SaveStation(byte[] body)
    {
        var (address, model, hasAddress) = ReadStationBody(body);
        if (model is null || (hasAddress && address is null))
            return Refuse(400, PageCodes.SetupBody, "body must be JSON { \"address\": \"AA:BB:CC:DD:EE:FF\", \"model\": \"<a known model>\" }, or { \"model\" } of the last cloud device list");
        if (PickStation(address, model, out var station) is { } refused) return refused;
        bool changed;
        try { changed = SaveStationChoice(station, () => StationFile.Write(config.DataDir, station)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Refuse(500, PageCodes.SetupSave, $"{StationFile.FileName} could not be written or {CapacityFile.FileName} not deleted ({e.GetType().Name}); nothing changed");
        }
        if (changed) StationChanged();
        log(station.Address.Length > 0
            ? $"setup: station {station.Address} ({station.Model}) saved on the page; polled from the next poll"
            : $"setup: station {station.Model} picked from the cloud account on the page; the cloud reads it from the next poll");
        return HttpResponse.Json(200, Write(w =>
        {
            w.WriteStartObject();
            w.WriteString("address", station.Address);
            w.WriteString("model", station.Model);
            w.WriteEndObject();
        }));
    }

    /// <summary>The body's model and address; the model is null when the body is not JSON with a string model, the address when it is absent or not a string.</summary>
    private static (string? Address, string? Model, bool HasAddress) ReadStationBody(byte[] body)
    {
        string? address = null, model = null;
        bool hasAddress = false;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String)
            {
                model = m.GetString();
                hasAddress = root.TryGetProperty("address", out var a);
                address = hasAddress && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
            }
        }
        catch (JsonException) { /* model stays null: refused by the caller */ }
        return (address, model, hasAddress);
    }

    /// <summary>The station to save: a cloud pick (no address) of the last cloud device list, else a scanned address with a known model; the refusal otherwise.</summary>
    private HttpResponse? PickStation(string? address, string model, out StationIdentity station)
    {
        station = new StationIdentity("", "");
        if (address is null)
        {
            // A cloud pick: the model as the last cloud device list spelled it; Bluetooth's tables need not know it.
            if (cloud?.LastModels.FirstOrDefault(l => string.Equals(l, model, StringComparison.OrdinalIgnoreCase)) is not { } listed)
                return Refuse(400, PageCodes.StationNotListed, $"\"{model}\" was not in the last cloud device list: list the account's stations again");
            station = new StationIdentity("", listed);
            return null;
        }
        if (!BleAddress.TryParse(address, out ulong parsed)) return Refuse(400, PageCodes.StationAddress, $"\"{address}\" is not a Bluetooth address (AA:BB:CC:DD:EE:FF)");
        string canonical = StationScan.Address(parsed);
        if (scan is null || !scan.LastFound.Contains(canonical)) return Refuse(400, PageCodes.StationNotScanned, $"{canonical} was not found by the last scan: scan again");
        if (!BleModels.Names.Contains(model, StringComparer.Ordinal)) return Refuse(400, PageCodes.StationModel, $"\"{model}\" is not a known model ({string.Join(", ", BleModels.Names)})");
        station = new StationIdentity(canonical, model);
        return null;
    }

    /// <summary>station.json deleted: config.json's mac and type apply again.</summary>
    private HttpResponse DeleteStation()
    {
        bool changed;
        try { changed = SaveStationChoice(null, () => File.Delete(StationFile.PathOf(config.DataDir))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Refuse(500, PageCodes.SetupSave, $"{StationFile.FileName} or {CapacityFile.FileName} could not be deleted ({e.GetType().Name}); nothing changed");
        }
        if (changed) StationChanged();
        string mac = config.Station.Address;
        log(string.Create(CultureInfo.InvariantCulture, $"setup: the page's station is cleared; config.json applies ({(mac.Length > 0 ? mac : "no mac")})"));
        return new HttpResponse(204, "text/plain; charset=utf-8", []);
    }

    /// <summary>
    /// The page's station (null = config.json's) saved by <paramref name="write"/>. Another station takes the page capacity of
    /// the old one with it: capacity.json goes first and comes back when the station's own file fails, so both change or neither.
    /// </summary>
    private bool SaveStationChoice(StationIdentity? station, Action write)
    {
        bool other = false;
        return config.SaveChoice(() =>
        {
            other = !config.Station.SameStation(station ?? config.ConfigStation);
            if (other) CapacityFile.Delete(config.DataDir);
            try { write(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (other && config.PageCapacityWh is { } wh) CapacityFile.Write(config.DataDir, wh);
                throw;
            }
        }, () =>
        {
            config.PageStation = station;
            if (other) config.PageCapacityWh = null;
        });
    }

    /// <summary>
    /// What belonged to the old station goes (design.md §4 Station identity): the cloud serial, the encrypted flag, the block
    /// lists, the learned efficiency, the drain's history. Only when the address or the model changed.
    /// </summary>
    private void StationChanged()
    {
        service.StationChanged();
        bluetooth?.ForgetStation();
        cloud?.ForgetSerial();
        store?.SetMeta(CloudBackfill.SerialKey, "");
        StationApi.ClearRuntimeMeta(store, config.EffectiveCapacityWh);
        config.BumpRuntime();   // an /api/now between the save and this clear reads the cleared data
    }

    /// <summary>[{ id, enabled, available, problem: { code, text } | null }] in polling order.</summary>
    private byte[] SourcesJson() => Write(w =>
    {
        w.WriteStartArray();
        foreach (var m in sources.OrderBy(m => m.Order))
        {
            var problem = m.Problem();
            w.WriteStartObject();
            w.WriteString("id", m.Id);
            w.WriteBoolean("enabled", m.Enabled());
            w.WriteBoolean("available", problem is null);
            if (problem is { } p)
            {
                w.WriteStartObject("problem");
                w.WriteString("code", p.Code);
                w.WriteString("text", p.Text);
                w.WriteEndObject();
            }
            else w.WriteNull("problem");
            w.WriteEndObject();
        }
        w.WriteEndArray();
    });

    /// <summary>One switch: saved (file first), applied from the next poll, the choice generation raised; the last one off resets the decision.</summary>
    private async Task<HttpResponse> SwitchAsync(string id, byte[] body, CancellationToken ct)
    {
        if (sources.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.Ordinal)) is null)
            return Refuse(400, PageCodes.SourceUnknown, $"no reading source \"{id}\" (known: {string.Join(", ", sources.Select(m => m.Id))})");
        bool? on = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("enabled", out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False)
                on = v.GetBoolean();
        }
        catch (JsonException) { /* on stays null: refused below */ }
        if (on is not { } enable) return Refuse(400, PageCodes.SetupBody, "body must be JSON { \"enabled\": true | false }");
        string[] enabled = [];
        try
        {
            config.SaveChoice(() =>
            {
                // Built under the choice's lock: two switches at once never save one over the other.
                enabled = [.. sources.Where(m => string.Equals(m.Id, id, StringComparison.Ordinal) ? enable : m.Enabled()).OrderBy(m => m.Order).Select(m => m.Id)];
                ReadingSourceFile.WriteEnabled(config.DataDir, enabled);
            }, () => (config.PageEnabled, config.PageSource) = (enabled, null));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Refuse(500, PageCodes.SetupSave, $"{ReadingSourceFile.FileName} could not be written ({e.GetType().Name}); nothing changed");
        }
        log($"reading source {id} switched {(enable ? "on" : "off")} on the page; on: {(config.SourcesOff ? "none" : string.Join(", ", config.PageEnabled ?? []))}");
        // The last switch off: the cut and the silence are cleared and an armed wake disarmed now, not at the next poll.
        if (config.SourcesOff) await service.SourcesOffAsync(ct);
        return HttpResponse.Json(200, SourcesJson());
    }

    internal static HttpResponse Refuse(int status, string code, string text) => HttpResponse.Json(status, Write(w =>
    {
        w.WriteStartObject();
        w.WriteString("code", code);
        w.WriteString("text", text);
        w.WriteEndObject();
    }));

    private static byte[] Write(Action<Utf8JsonWriter> body)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) body(w);
        return ms.ToArray();
    }
}
