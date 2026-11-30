using System.Text;
using System.Text.Json;
using BluettiWatcher.DtekWatcher;
using BluettiWatcher.Http;
using BluettiWatcher.Storage;
using BluettiWatcher.Tests.DtekWatcher;
using static BluettiWatcher.Tests.Fx;

namespace BluettiWatcher.Tests;

/// <summary>GET, PUT /api/settings/outage-schedule and POST its /refresh (api.md; design.md §11 rules 30, 31). No port is opened.</summary>
public sealed class OutageScheduleApiTests : IDisposable
{
    private const int Port = 18940;
    private const string Route = "/api/settings/outage-schedule";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bluetti-watcher-test-" + Guid.NewGuid().ToString("N"));
    private readonly StationStore _store;
    private readonly StationService _service;
    private readonly FakeSource _source = new();
    private readonly DtekWatcherGuard _dtek;
    private readonly StationApi _api;

    public OutageScheduleApiTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new StationStore(Path.Combine(_dir, "station.db"));
        // the module off in config.json: the routes answer all the same
        var cfg = new StationConfig { DataDir = _dir, Port = Port, DtekWatcher = new DtekConfig { Queues = ["GPV4.1"] } };
        var clock = new ManualClock(T0);
        _service = new StationService(cfg, new QueueReader(), new FakeActions(), new FakeHibernator(true), new FixedFlag(Station), _store, clock, _ => { });
        var seam = new DtekStore(_store);
        var settings = new DtekSourceSettings(cfg, _ => { });
        _dtek = new DtekWatcherGuard(cfg, seam, clock, _ => { }, () => new DtekWatcherService(cfg, () => _source, seam, clock, _ => { }, settings), settings);
        _api = new StationApi(cfg, _service, _store, clock, T0, _dtek);
    }

    public void Dispose()
    {
        _dtek.Dispose();
        _source.Dispose();
        _service.Dispose();
        _store.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static readonly (string, string) Host = ("Host", $"127.0.0.1:{Port}");
    private static readonly (string, string) XStation = ("X-Station", "1");

    private Task<HttpResponse> Send(string method, string path, string? body, params (string, string)[] headers)
    {
        var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in headers) h[k] = v;
        return _api.HandleAsync(new HttpRequest(method, path, new Dictionary<string, string>(), h, Encoding.UTF8.GetBytes(body ?? "")), CancellationToken.None);
    }

    private Task<HttpResponse> Put(string url) => Send("PUT", Route, JsonSerializer.Serialize(new Dictionary<string, string> { ["url"] = url }), Host, XStation);

    private static JsonElement Json(HttpResponse r) => JsonDocument.Parse(r.Body).RootElement.Clone();

    // api.md Outage schedule source; design.md §11 rule 31
    [Fact]
    public async Task Unguarded_writes_are_403_and_bad_urls_are_400_with_a_code()
    {
        // writes without the guard's header, or from a foreign page: refused, nothing saved
        Assert.Equal(403, (await Send("PUT", Route, """{"url":"https://a.example.org/x"}""", Host)).Status);
        Assert.Equal(403, (await Send("PUT", Route, """{"url":"https://a.example.org/x"}""", Host, XStation, ("Origin", "http://evil.example"))).Status);
        Assert.Equal(403, (await Send("POST", Route + "/refresh", null, Host)).Status);
        Assert.False(File.Exists(DtekSourceFile.PathOf(_dir)));

        foreach (var (url, code) in new[]
        {
            ("http://a.example.org/x.json", "outage-url-https"),
            ("a.example.org/x.json", "outage-url-https"),
            ("https://a.example.org:8443/x.json", "outage-url-https"),
            ("https://user:pw@a.example.org/x.json", "outage-url-https"),
            ("https://127.0.0.1/x.json", "outage-url-host"),
            ("https://[::1]/x.json", "outage-url-host"),
            ("https://localhost/x.json", "outage-url-host"),
            ("https://LOCALHOST./x.json", "outage-url-host"),
            ("https://evil.localhost/x.json", "outage-url-host"),
            ("https://a.example.org/" + new string('x', 2049 - "https://a.example.org/".Length), "outage-url-long"),
        })
        {
            var r = await Put(url);
            Assert.Equal((400, code), (r.Status, Json(r).GetProperty("code").GetString()));
            Assert.NotEmpty(Json(r).GetProperty("text").GetString()!);
        }
        var body = await Send("PUT", Route, """{"address":"x"}""", Host, XStation);
        Assert.Equal((400, "outage-url-body"), (body.Status, Json(body).GetProperty("code").GetString()));
        Assert.False(File.Exists(DtekSourceFile.PathOf(_dir)));

        // 2048 characters and a query are fine: 200 with the GET's shape, the module on
        string longest = "https://a.example.org/q?queue=4.1&x=" + new string('y', 2048 - "https://a.example.org/q?queue=4.1&x=".Length);
        var ok = await Put(longest);
        Assert.Equal(200, ok.Status);
        Assert.Equal((longest, longest, true), (Json(ok).GetProperty("url").GetString(), Json(ok).GetProperty("effectiveUrl").GetString(), Json(ok).GetProperty("enabled").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, Json(ok).GetProperty("triedAt").ValueKind);
        Assert.Equal("", Json(ok).GetProperty("error").GetString());
        var get = await Send("GET", Route, null, Host);
        Assert.Equal((200, longest), (get.Status, Json(get).GetProperty("url").GetString()));

        var refresh = await Send("POST", Route + "/refresh", null, Host, XStation);
        Assert.Equal((202, true), (refresh.Status, Json(refresh).GetProperty("accepted").GetBoolean()));
        Assert.Equal(405, (await Send("GET", Route + "/refresh", null, Host)).Status);
        Assert.Equal(405, (await Send("POST", Route, null, Host, XStation)).Status);

        // empty: back to config.json, the module off as configured, the GET still answers
        var back = await Put("");
        Assert.Equal((200, "", DtekConfig.DefaultDatasetUrl, false), (back.Status, Json(back).GetProperty("url").GetString(), Json(back).GetProperty("effectiveUrl").GetString(), Json(back).GetProperty("enabled").GetBoolean()));

        // a data directory that cannot be written: 500 with its code, nothing changed in memory
        var blocked = Path.Combine(_dir, "blocked");
        await File.WriteAllTextAsync(blocked, "a file where the directory should be", TestContext.Current.CancellationToken);
        var cfg = new StationConfig { DataDir = Path.Combine(blocked, "data"), Port = Port };
        var settings = new DtekSourceSettings(cfg, _ => { });
        Assert.Equal("outage-url-save", settings.Set("https://a.example.org/x.json")?.Code);
        Assert.Null(settings.Url);
        using var guard = new DtekWatcherGuard(cfg, new DtekStore(_store), new ManualClock(T0), _ => { }, () => new DtekWatcherService(cfg, () => _source, new DtekStore(_store), new ManualClock(T0), _ => { }, settings), settings);
        var api = new StationApi(cfg, _service, _store, new ManualClock(T0), T0, guard);
        var failed = await api.HandleAsync(new HttpRequest("PUT", Route, new Dictionary<string, string>(), new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Host"] = $"127.0.0.1:{Port}", ["X-Station"] = "1" },
            Encoding.UTF8.GetBytes("""{"url":"https://a.example.org/x.json"}""")), CancellationToken.None);
        Assert.Equal((500, "outage-url-save"), (failed.Status, Json(failed).GetProperty("code").GetString()));
    }
}
