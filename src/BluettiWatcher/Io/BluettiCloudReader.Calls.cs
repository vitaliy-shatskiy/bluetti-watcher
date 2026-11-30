using System.Net;
using System.Text.Json;
using BluettiWatcher.Decision;

namespace BluettiWatcher.Io;

internal sealed partial class BluettiCloudReader
{
    /// <summary>
    /// Both calls only read: with no answer at all (a timeout, a failed connection) one is sent once more; an answer never is.
    /// <paramref name="name"/> names the call in the reason; <paramref name="send"/> builds a fresh request each time.
    /// </summary>
    private async Task<(HttpStatusCode Status, string? Body, string Why)> RetriedAsync(string name, Func<Task<(HttpStatusCode Status, string? Body, string Why)>> send)
    {
        var (status, body, why) = await send();
        if (body is not null) return (status, body, "");
        string first = why;
        (status, body, why) = await send();
        if (body is null) return (default, null, string.Equals(why, first, StringComparison.Ordinal) ? $"{name}: {first}, again on retry" : $"{name}: {first}, then {why} on retry");
        log($"cloud: {name} answered on the second try (first: {first})");
        return (status, body, "");
    }

    /// <summary>The device list, read only for the station's serial (design.md §4 AC2): its values are no reading.</summary>
    private Task<(int? MsgCode, Reading? Reading, string Why)> DevicesAsync(string access, CancellationToken ct) => DeviceListAsync(access, root =>
    {
        string type = config.Station.Model;
        if (Serial(root, type) is not { } sn)
        {
            _noDevice = $"no {type} in the cloud account";
            return _noDevice;
        }
        (_serial, _noDevice) = (sn, null);
        return "";
    }, ct);

    /// <summary>One read of the device list; <paramref name="answered"/> takes an answer with msgCode 0 and says why it is no use ("" = it is).</summary>
    private async Task<(int? MsgCode, Reading? Reading, string Why)> DeviceListAsync(string access, Func<JsonElement, string> answered, CancellationToken ct)
    {
        var (status, body, why) = await RetriedAsync("devices", () => DevicesOnceAsync(access, ct));
        if (body is null) return (null, null, why);
        if (status != HttpStatusCode.OK) return (null, null, Invariant($"devices answered HTTP {(int)status}"));
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, null, "the devices answer is not an object");
            if (MsgCode(root) is not { } code) return (null, null, "the devices answer has no msgCode");
            if (code != 0) return (code, null, Invariant($"msgCode {code}"));
            return (code, null, answered(root));
        }
        catch (JsonException) { return (null, null, "the devices answer is not JSON"); }
    }

    /// <summary>The device list's models for the setup card: at most one cloud call per 15 s after one that answered (<see cref="SpacedAsk{T}"/>), the answer of the last kept for the save.</summary>
    private readonly SpacedAsk<CloudModels> _models = new(time, m => string.Equals(m.State, "failed", StringComparison.Ordinal));

    /// <summary>
    /// design.md §4 First-run setup, the cloud's list: each model of the signed-in account once, in the account's order.
    /// Signed out = no call. Under the reader's lock, as a poll, and never touching the station's serial.
    /// </summary>
    internal Task<CloudModels> ModelsAsync(CancellationToken ct) =>
        string.Equals(AccountStatus().State, "signed-out", StringComparison.Ordinal) ? Task.FromResult(new CloudModels([], "signed-out", "")) : _models.AskAsync(ModelsOnceAsync, ct);

    /// <summary>The models the last list held; empty before one was asked or after a sign-in or sign-out.</summary>
    internal IReadOnlyList<string> LastModels => _models.TryLast(out var last) ? last.Models : [];

    private async Task<CloudModels> ModelsOnceAsync()
    {
        IReadOnlyList<string> models = [];
        // On no request's token (SpacedAsk); the gate is the one a poll waits on. A failed call is a reason, never a throw (SendAsync).
        await _gate.WaitAsync(CancellationToken.None);
        try
        {
            var (_, why) = await WithTokenAsync((access, c) => DeviceListAsync(access, root =>
            {
                models = Models(root);
                return "";
            }, c), CancellationToken.None);
            return why.Length == 0 ? new CloudModels(models, "ok", "") : new CloudModels([], "failed", why);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Each device's model once (any case), in the list's order, cut at the first separator (the cloud says "AC200PL-AC200PL");
    /// never the serial or a name.
    /// </summary>
    internal static IReadOnlyList<string> Models(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return [];
        var models = new List<string>();
        foreach (var d in data.EnumerateArray())
        {
            if (d.ValueKind != JsonValueKind.Object || Str(d, "model") is not { Length: > 0 } model) continue;
            int end = 0;
            while (end < model.Length && char.IsAsciiLetterOrDigit(model[end])) end++;
            string name = model[..end];
            if (name.Length > 0 && !models.Contains(name, StringComparer.OrdinalIgnoreCase)) models.Add(name);
        }
        return models;
    }

    /// <summary>The <c>sn</c> of the first device whose model starts with <paramref name="type"/>, online or not; null when there is none.</summary>
    internal static string? Serial(JsonElement root, string type)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return null;
        // The exact model first: an account with AC60 and AC60P and the station AC60 takes the AC60. Exact = the name ends
        // where the model does or at a separator (the cloud says "AC200PL-AC200PL").
        foreach (bool exact in (ReadOnlySpan<bool>)[true, false])
            foreach (var d in data.EnumerateArray())
                if (d.ValueKind == JsonValueKind.Object && Str(d, "model") is { } model && model.StartsWith(type, StringComparison.OrdinalIgnoreCase)
                    && (!exact || model.Length == type.Length || !char.IsAsciiLetterOrDigit(model[type.Length])))
                    return Str(d, "sn") is { Length: > 0 } sn ? sn : null;
        return null;
    }

    private async Task<(HttpStatusCode Status, string? Body, string Why)> DevicesOnceAsync(string access, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(DevicesUrl));
        Headers(req, access);
        return await SendAsync(req, ct);
    }

    private static void Headers(HttpRequestMessage req, string access)
    {
        req.Headers.TryAddWithoutValidation("Authorization", access);   // raw, no "Bearer"
        req.Headers.Add("x-os", "open");
        req.Headers.Add("x-app-key", AppKey);
        req.Headers.Add("x-app-ver", AppVer);
    }

    /// <summary>The live state of the station <paramref name="serial"/> (the app's own read, design.md §4 AC2).</summary>
    private async Task<(int? MsgCode, Reading? Reading, string Why)> LastAliveAsync(string access, string serial, CancellationToken ct)
    {
        var (status, body, why) = await RetriedAsync("live state", () => LastAliveOnceAsync(access, serial, ct));
        if (body is null) return (null, null, why);
        if (status != HttpStatusCode.OK) return (null, null, Invariant($"the live state answered HTTP {(int)status}"));
        try
        {
            using var doc = JsonDocument.Parse(body);
            return ParseLastAlive(doc.RootElement, time.GetUtcNow(), time.LocalTimeZone, config.CloudLiveMaxAgeSec);
        }
        catch (JsonException) { return (null, null, "the live state answer is not JSON"); }
    }

    private async Task<(HttpStatusCode Status, string? Body, string Why)> LastAliveOnceAsync(string access, string serial, CancellationToken ct)
    {
        var json = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(json))
        {
            w.WriteStartObject();
            w.WriteString("deviceSn", serial);
            w.WriteEndObject();
        }
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(LastAliveUrl))
        {
            Content = new StringContent(System.Text.Encoding.UTF8.GetString(json.WrittenSpan), System.Text.Encoding.UTF8, "application/json"),
        };
        Headers(req, access);
        return await SendAsync(req, ct);
    }

    /// <summary>Body null = no answer; the reason names the failure's kind only, never its message (it may echo the request).</summary>
    private async Task<(HttpStatusCode Status, string? Body, string Why)> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        using var cap = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cap.CancelAfter(Timeout);
        try
        {
            using var resp = await _http.SendAsync(req, cap.Token);
            return (resp.StatusCode, await resp.Content.ReadAsStringAsync(cap.Token), "");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (default, null, Invariant($"timed out after {Timeout.TotalSeconds:0.#} s"));
        }
        catch (HttpRequestException e)
        {
            return (default, null, $"HTTP failed ({e.HttpRequestError})");
        }
    }
}
