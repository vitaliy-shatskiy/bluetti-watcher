using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace BluettiWatcher.Io;

/// <summary>
/// The station's own history from the BLUETTI cloud statistics API (design.md §4a), with the token and headers of
/// <see cref="BluettiCloudReader"/> on its own connection pool (<see cref="NewHandler"/>). READ ONLY, FOREVER: a request is
/// built only for the two statistics paths below, with only their query fields; any other path throws before a request
/// exists, and no redirect is followed.
/// </summary>
internal sealed class CloudHistoryReader(HttpMessageHandler handler) : IDisposable
{
    /// <summary>The service's handler for this reader: a redirect is never followed, so no request reaches a path off the allow-list.</summary>
    internal static SocketsHttpHandler NewHandler() => new() { PooledConnectionLifetime = TimeSpan.FromMinutes(10), AllowAutoRedirect = false };

    private const string Base = "https://gw.bluettipower.com";
    // The whole allow-list. Not configurable: no other path of the BLUETTI API may ever be called from here.
    private const string PowerPath = "/api/bluiotdata/dashboard/v2/getDevicePowerStatistics";
    private const string EnergyPath = "/api/bluiotdata/dashboard/v2/getDeviceEnergyStatistics";

    private readonly HttpClient _http = new(handler, disposeHandler: false) { Timeout = System.Threading.Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 1 << 20 };

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);

    public void Dispose() => _http.Dispose();

    /// <summary>One day's power curve of the station <paramref name="serial"/>, the day's labels read in <paramref name="zone"/>.</summary>
    public async Task<HistoryDay> PowerDayAsync(string access, string serial, DateOnly day, TimeZoneInfo zone, CancellationToken ct)
    {
        var (status, body, why) = await PostAsync(PowerPath, access, serial, day, 0, ct);
        if (body is null) return new HistoryDay(null, [], false, why);
        if ((int)status is >= 300 and < 400) return new HistoryDay(null, [], false, string.Create(CultureInfo.InvariantCulture, $"answered a redirect (HTTP {(int)status}), not followed"));
        if (status != HttpStatusCode.OK) return new HistoryDay(null, [], false, string.Create(CultureInfo.InvariantCulture, $"answered HTTP {(int)status}"));
        try
        {
            using var doc = JsonDocument.Parse(body);
            return ParsePower(doc.RootElement, zone);
        }
        catch (JsonException) { return new HistoryDay(null, [], false, "the answer is not JSON"); }
    }

    /// <summary>
    /// The only way out of this class. <paramref name="path"/> off the allow-list throws before anything is built; the
    /// body holds the read query fields of that path and nothing else (<paramref name="energyFlag"/>: 0 day, 1 month, 2 year).
    /// </summary>
    internal async Task<(HttpStatusCode Status, string? Body, string Why)> PostAsync(string path, string access, string serial, DateOnly day, int energyFlag, CancellationToken ct)
    {
        if (path is not (PowerPath or EnergyPath)) throw new InvalidOperationException("cloud history: a path off the read-only allow-list is never called");
        if (energyFlag is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(energyFlag));
        using var json = new MemoryStream();
        using (var w = new Utf8JsonWriter(json))
        {
            w.WriteStartObject();
            w.WriteString("deviceSn", serial);
            w.WriteString("startDate", day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            w.WriteBoolean("remoteFlag", false);
            w.WriteBoolean("installerFlag", false);
            if (string.Equals(path, PowerPath, StringComparison.Ordinal))
            {
                w.WriteString("typeFlag", "pv");
                w.WriteNumber("queryType", 1);
            }
            else w.WriteNumber("flag", energyFlag);
            w.WriteEndObject();
        }
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(Base + path))
        {
            Content = new StringContent(Encoding.UTF8.GetString(json.ToArray()), Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("Authorization", access);   // raw, no "Bearer", as the device list
        req.Headers.Add("x-os", "open");
        req.Headers.Add("x-app-key", BluettiCloudReader.AppKey);
        req.Headers.Add("x-app-ver", BluettiCloudReader.AppVer);
        using var cap = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cap.CancelAfter(Timeout);
        try
        {
            using var resp = await _http.SendAsync(req, cap.Token);
            return (resp.StatusCode, await resp.Content.ReadAsStringAsync(cap.Token), "");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (default, null, string.Create(CultureInfo.InvariantCulture, $"timed out after {Timeout.TotalSeconds:0.#} s"));
        }
        catch (HttpRequestException e)
        {
            return (default, null, $"HTTP failed ({e.HttpRequestError})");   // the kind only: the message may echo the request
        }
    }

    /// <summary>
    /// <c>data.chart_x</c> local labels "yyyy-MM-dd HH:mm" and <c>data.chart_y</c> series <c>{title, data[]}</c>: soc,
    /// grid (AC in), ac (AC out), pv (DC in), dc (DC out). A point needs a SOC above 0 (a later point of today, or an
    /// hour the station sent nothing, has none). A day whose first two adjacent readable labels are not 5 minutes apart is
    /// hourly: no points.
    /// On the fall-back day a repeated label is the summer hour the first time and the winter hour the second; a label
    /// in the spring-forward hour does not exist and is dropped.
    /// </summary>
    internal static HistoryDay ParsePower(JsonElement root, TimeZoneInfo zone)
    {
        if (root.ValueKind != JsonValueKind.Object) return new HistoryDay(null, [], false, "the answer is not an object");
        int? code = root.TryGetProperty("msgCode", out var mc) && mc.ValueKind == JsonValueKind.Number && mc.TryGetInt32(out int c) ? c : null;
        if (code is null) return new HistoryDay(null, [], false, "the answer has no msgCode");
        if (code != 0) return new HistoryDay(code, [], false, string.Create(CultureInfo.InvariantCulture, $"msgCode {code}"));
        if (!TryChart(root, out var xs, out var ys)) return new HistoryDay(code, [], false, "the answer has no chart");
        var labels = Labels(xs);
        if (IsHourly(labels)) return new HistoryDay(code, [], true, "");
        var series = Series(ys);
        var points = new List<HistoryPoint>(labels.Count);
        var seen = new Dictionary<DateTime, int>();
        for (int i = 0; i < labels.Count; i++)
        {
            if (labels[i] is not { } local) continue;
            int occurrence = seen[local] = seen.GetValueOrDefault(local, -1) + 1;
            if (Offset(zone, local, occurrence) is not { } offset) continue;
            if (Value(series, "soc", i) is not { } soc || soc <= 0) continue;
            points.Add(new HistoryPoint(new DateTimeOffset(local, offset), soc, Value(series, "grid", i), Value(series, "pv", i), Value(series, "ac", i), Value(series, "dc", i)));
        }
        return new HistoryDay(code, points, false, "");
    }

    private static bool TryChart(JsonElement root, out JsonElement xs, out JsonElement ys)
    {
        ys = default;
        xs = default;
        return root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("chart_x", out xs) && xs.ValueKind == JsonValueKind.Array
            && data.TryGetProperty("chart_y", out ys) && ys.ValueKind == JsonValueKind.Array;
    }

    private static List<DateTime?> Labels(JsonElement xs)
    {
        var labels = new List<DateTime?>();
        foreach (var x in xs.EnumerateArray())
            labels.Add(x.ValueKind == JsonValueKind.String && DateTime.TryParseExact(x.GetString(), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null);
        return labels;
    }

    /// <summary>The first two adjacent readable labels are not 5 minutes apart.</summary>
    private static bool IsHourly(List<DateTime?> labels)
    {
        for (int i = 0; i + 1 < labels.Count; i++)
        {
            if (labels[i] is not { } a || labels[i + 1] is not { } b) continue;
            return b - a != TimeSpan.FromMinutes(5);
        }
        return false;
    }

    private static Dictionary<string, JsonElement> Series(JsonElement ys)
    {
        var series = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var y in ys.EnumerateArray())
            if (y.ValueKind == JsonValueKind.Object && y.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String
                && y.TryGetProperty("data", out var values) && values.ValueKind == JsonValueKind.Array)
                series.TryAdd(title.GetString()!, values);
        return series;
    }

    private static double? Value(Dictionary<string, JsonElement> series, string name, int i)
    {
        if (!series.TryGetValue(name, out var values) || i >= values.GetArrayLength()) return null;
        var v = values[i];
        double n = 0;
        bool ok = v.ValueKind == JsonValueKind.Number ? v.TryGetDouble(out n)
            : v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out n);
        return ok && double.IsFinite(n) ? n : null;
    }

    /// <summary>
    /// The label's offset: a repeated label is the summer hour the first time and the winter hour the second; a label the
    /// zone skips, or one repeated outside a clock change, is null.
    /// </summary>
    private static TimeSpan? Offset(TimeZoneInfo zone, DateTime local, int occurrence)
    {
        if (zone.IsInvalidTime(local)) return null;
        if (zone.IsAmbiguousTime(local))
        {
            var both = zone.GetAmbiguousTimeOffsets(local).OrderByDescending(o => o).ToArray();
            return occurrence < both.Length ? both[occurrence] : null;
        }
        return occurrence > 0 ? null : zone.GetUtcOffset(local);
    }
}
