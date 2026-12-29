using System.Text;
using System.Text.Json;
using BluettiWatcher.Decision;
using BluettiWatcher.Http;
using BluettiWatcher.Io;
using BluettiWatcher.Runtime;
using BluettiWatcher.Storage;
using static BluettiWatcher.Tests.Fx;

namespace BluettiWatcher.Tests;

/// <summary>GET and PUT /api/settings/capacity and nullable capacityWh on /api/now. No port is opened.</summary>
public sealed class CapacityApiTests : IDisposable
{
    private const int Port = 18940;
    private const string Route = "/api/settings/capacity";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bluetti-watcher-capapi-" + Guid.NewGuid().ToString("N"));
    private readonly StationStore _store;
    private readonly List<string> _logs = [];

    public CapacityApiTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new StationStore(Path.Combine(_dir, "station.db"));
    }

    public void Dispose()
    {
        _store.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static readonly (string, string) Host = ("Host", $"127.0.0.1:{Port}");
    private static readonly (string, string) XStation = ("X-Station", "1");

    private static HttpRequest Req(string method, string path, string? body = null, params (string, string)[] headers)
    {
        var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in headers) h[k] = v;
        return new HttpRequest(method, path, new Dictionary<string, string>(), h, Encoding.UTF8.GetBytes(body ?? ""));
    }

    private (StationConfig Cfg, StationService Svc, StationApi Api, ManualClock Clock) Create(Action<StationConfig>? configure = null, string? dataDir = null)
    {
        var cfg = new StationConfig { DataDir = dataDir ?? _dir, Port = Port, Type = "EL100V2", FittedRuntime = true };
        configure?.Invoke(cfg);
        var clock = new ManualClock(T0);
        var svc = new StationService(cfg, new QueueReader(), new FakeActions(), new FakeHibernator(true), new FixedFlag(Station), _store, clock, _logs.Add);
        var api = new StationApi(cfg, svc, _store, clock, T0, log: _logs.Add);
        return (cfg, svc, api, clock);
    }

    private static JsonElement Json(HttpResponse r) => JsonDocument.Parse(r.Body).RootElement.Clone();

    private static string OldModel(long at) =>
        new FittedRuntime(new LossFit(2, 0.05, 10), null, null, at).Format();

    private static void SeedDischarge(StationStore store, DateTimeOffset end, int minutes)
    {
        for (int m = -minutes; m < 0; m++)
            store.AddReading(end.AddMinutes(m), new Reading(100 - (m + minutes) / 6.0, 0, 200, "INVERTER_OUTPUT"), ReadingStatus.Accepted, "");
    }

    [Fact]
    public async Task Get_reports_model_unknown_and_config_sources()
    {
        var (_, elSvc, elApi, _) = Create(c => c.Type = "EL100V2");
        using (elSvc)
        {
            var r = await elApi.HandleAsync(Req("GET", Route, null, Host), CancellationToken.None);
            Assert.Equal(200, r.Status);
            var j = Json(r);
            Assert.Equal(JsonValueKind.Null, j.GetProperty("capacityWh").ValueKind);
            Assert.Equal(1024, j.GetProperty("effectiveCapacityWh").GetInt32());
            Assert.Equal("model", j.GetProperty("source").GetString());
            Assert.Equal(1024, j.GetProperty("modelCapacityWh").GetInt32());
        }

        var (_, acSvc, acApi, _) = Create(c => c.Type = "AC500");
        using (acSvc)
        {
            var r = await acApi.HandleAsync(Req("GET", Route, null, Host), CancellationToken.None);
            Assert.Equal(200, r.Status);
            var j = Json(r);
            Assert.Equal(JsonValueKind.Null, j.GetProperty("capacityWh").ValueKind);
            Assert.Equal(JsonValueKind.Null, j.GetProperty("effectiveCapacityWh").ValueKind);
            Assert.Equal("unknown", j.GetProperty("source").GetString());
            Assert.Equal(JsonValueKind.Null, j.GetProperty("modelCapacityWh").ValueKind);
        }

        var (_, cfgSvc, cfgApi, _) = Create(c => { c.Type = "EL100V2"; c.CapacityWh = 2048; });
        using (cfgSvc)
        {
            var r = await cfgApi.HandleAsync(Req("GET", Route, null, Host), CancellationToken.None);
            Assert.Equal(200, r.Status);
            var j = Json(r);
            Assert.Equal(JsonValueKind.Null, j.GetProperty("capacityWh").ValueKind);
            Assert.Equal(2048, j.GetProperty("effectiveCapacityWh").GetInt32());
            Assert.Equal("config", j.GetProperty("source").GetString());
            Assert.Equal(1024, j.GetProperty("modelCapacityWh").GetInt32());
        }
    }

    [Fact]
    public async Task Write_guards_and_method_checks_refuse_invalid_requests()
    {
        var (_, svc, api, _) = Create();
        using (svc)
        {
            Assert.Equal(403, (await api.HandleAsync(Req("PUT", Route, """{"capacityWh":2048}""", Host), CancellationToken.None)).Status);
            Assert.Equal(403, (await api.HandleAsync(Req("PUT", Route, """{"capacityWh":2048}""", Host, ("X-Station", "true")), CancellationToken.None)).Status);
            Assert.Equal(403, (await api.HandleAsync(Req("PUT", Route, """{"capacityWh":2048}""", Host, XStation, ("Origin", "http://evil.example")), CancellationToken.None)).Status);
            Assert.Equal(403, (await api.HandleAsync(Req("PUT", Route, """{"capacityWh":2048}""", ("Host", "evil.example"), XStation), CancellationToken.None)).Status);
            Assert.Equal(403, (await api.HandleAsync(Req("GET", Route, null, ("Host", "evil.example")), CancellationToken.None)).Status);
            Assert.Equal(405, (await api.HandleAsync(Req("POST", Route, """{"capacityWh":2048}""", Host, XStation), CancellationToken.None)).Status);
            Assert.Equal(405, (await api.HandleAsync(Req("DELETE", Route, null, Host, XStation), CancellationToken.None)).Status);
            Assert.False(File.Exists(CapacityFile.PathOf(_dir)));
        }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not-json")]
    [InlineData("""{"capacityWh":"1024"}""")]
    [InlineData("""{"capacityWh":1024.5}""")]
    [InlineData("""{"capacityWh":true}""")]
    [InlineData("""{"capacityWh":99999999999999999999}""")]
    [InlineData("[1024]")]
    public async Task Put_bad_body_returns_400_capacity_body(string body)
    {
        var (cfg, svc, api, _) = Create();
        using (svc)
        {
            var r = await api.HandleAsync(Req("PUT", Route, body, Host, XStation), CancellationToken.None);
            Assert.Equal(400, r.Status);
            var j = Json(r);
            Assert.Equal("capacity-body", j.GetProperty("code").GetString());
            Assert.NotEmpty(j.GetProperty("text").GetString()!);
            Assert.Null(cfg.PageCapacityWh);
            Assert.False(File.Exists(CapacityFile.PathOf(_dir)));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    [InlineData(49)]
    [InlineData(100001)]
    public async Task Put_out_of_range_returns_400_capacity_range(int wh)
    {
        var (cfg, svc, api, _) = Create();
        using (svc)
        {
            var r = await api.HandleAsync(Req("PUT", Route, $$"""{"capacityWh":{{wh}}}""", Host, XStation), CancellationToken.None);
            Assert.Equal(400, r.Status);
            var j = Json(r);
            Assert.Equal("capacity-range", j.GetProperty("code").GetString());
            Assert.NotEmpty(j.GetProperty("text").GetString()!);
            Assert.Null(cfg.PageCapacityWh);
            Assert.False(File.Exists(CapacityFile.PathOf(_dir)));
        }
    }

    [Fact]
    public async Task Put_valid_capacity_persists_resets_runtime_meta_preserves_stationChangedAt_and_refits()
    {
        long changedAt = T0.AddDays(-2).ToUnixTimeSeconds();
        _store.SetMeta(StationService.StationChangedKey, changedAt.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SeedDischarge(_store, T0, 200);
        _store.SetMeta(StationApi.RuntimeCapacityKey, "1024");
        _store.SetMeta(StationApi.LearnedKey, $"0.82;{T0.AddMinutes(-10).ToUnixTimeSeconds()}");
        string oldModel = OldModel(T0.AddMinutes(-10).ToUnixTimeSeconds());
        _store.SetMeta(StationApi.ModelKey, oldModel);

        var (cfg, svc, api, _) = Create(c => c.Type = "EL100V2");
        using (svc)
        {
            long genBefore = cfg.ChoiceGeneration;
            var r = await api.HandleAsync(Req("PUT", Route, """{"capacityWh":2048}""", Host, XStation), CancellationToken.None);
            Assert.Equal(200, r.Status);
            var j = Json(r);
            Assert.Equal(2048, j.GetProperty("capacityWh").GetInt32());
            Assert.Equal(2048, j.GetProperty("effectiveCapacityWh").GetInt32());
            Assert.Equal("page", j.GetProperty("source").GetString());
            Assert.Equal(1024, j.GetProperty("modelCapacityWh").GetInt32());

            Assert.Equal(2048, CapacityFile.Read(_dir, _ => { }));
            Assert.Equal("", _store.GetMeta(StationApi.LearnedKey));
            Assert.Equal("", _store.GetMeta(StationApi.ModelKey));
            Assert.Equal("2048", _store.GetMeta(StationApi.RuntimeCapacityKey));
            Assert.Equal(changedAt.ToString(System.Globalization.CultureInfo.InvariantCulture), _store.GetMeta(StationService.StationChangedKey));
            Assert.Equal(genBefore, cfg.ChoiceGeneration);   // a poll in flight keeps its reading

            // /api/now reports 2048 Wh and refits on existing station readings since stationChangedAt did not move.
            var nowResp = await api.HandleAsync(Req("GET", "/api/now", null, Host), CancellationToken.None);
            Assert.Equal(200, nowResp.Status);
            var now = Json(nowResp);
            Assert.Equal(2048, now.GetProperty("capacityWh").GetInt32());
            Assert.Equal(JsonValueKind.Null, now.GetProperty("learnedEfficiency").ValueKind);
            string refittedRaw = _store.GetMeta(StationApi.ModelKey) ?? "";
            Assert.NotEqual(oldModel, refittedRaw);
            var refitted = FittedRuntime.Parse(refittedRaw, cfg);
            Assert.NotNull(refitted);
            Assert.True(refitted.Fit.CleanHours > 0);
            Assert.Equal(changedAt, svc.ModelFrom(T0.ToUnixTimeSeconds()));
        }
    }

    [Theory]
    [InlineData(50)]
    [InlineData(100_000)]
    public async Task Put_accepts_min_and_max_bounds(int wh)
    {
        var (_, svc, api, _) = Create();
        using (svc)
        {
            var r = await api.HandleAsync(Req("PUT", Route, $$"""{"capacityWh":{{wh}}}""", Host, XStation), CancellationToken.None);
            Assert.Equal(200, r.Status);
            Assert.Equal(wh, Json(r).GetProperty("capacityWh").GetInt32());
            Assert.Equal(wh, CapacityFile.Read(_dir, _ => { }));
        }
    }

    [Fact]
    public async Task Put_null_deletes_override_reverts_to_model_and_resets_runtime_meta()
    {
        CapacityFile.Write(_dir, 2048);
        _store.SetMeta(StationApi.RuntimeCapacityKey, "2048");
        _store.SetMeta(StationApi.LearnedKey, $"0.84;{T0.AddMinutes(-5).ToUnixTimeSeconds()}");
        _store.SetMeta(StationApi.ModelKey, OldModel(T0.AddMinutes(-5).ToUnixTimeSeconds()));

        var (cfg, svc, api, _) = Create(c => { c.Type = "EL100V2"; c.PageCapacityWh = 2048; });
        using (svc)
        {
            var r = await api.HandleAsync(Req("PUT", Route, """{"capacityWh":null}""", Host, XStation), CancellationToken.None);
            Assert.Equal(200, r.Status);
            var j = Json(r);
            Assert.Equal(JsonValueKind.Null, j.GetProperty("capacityWh").ValueKind);
            Assert.Equal(1024, j.GetProperty("effectiveCapacityWh").GetInt32());
            Assert.Equal("model", j.GetProperty("source").GetString());
            Assert.Equal(1024, j.GetProperty("modelCapacityWh").GetInt32());

            Assert.False(File.Exists(CapacityFile.PathOf(_dir)));
            Assert.Null(cfg.PageCapacityWh);
            Assert.Equal("", _store.GetMeta(StationApi.LearnedKey));
            Assert.Equal("", _store.GetMeta(StationApi.ModelKey));
            Assert.Equal("1024", _store.GetMeta(StationApi.RuntimeCapacityKey));
        }
    }

    [Fact]
    public async Task Put_same_effective_capacity_persists_page_source_without_clearing_runtime_meta()
    {
        string learned = $"0.85;{T0.AddMinutes(-5).ToUnixTimeSeconds()}";
        _store.SetMeta(StationApi.RuntimeCapacityKey, "1024");
        _store.SetMeta(StationApi.LearnedKey, learned);

        var (cfg, svc, api, _) = Create(c => c.Type = "EL100V2");
        using (svc)
        {
            var r = await api.HandleAsync(Req("PUT", Route, """{"capacityWh":1024}""", Host, XStation), CancellationToken.None);
            Assert.Equal(200, r.Status);
            var j = Json(r);
            Assert.Equal(1024, j.GetProperty("capacityWh").GetInt32());
            Assert.Equal("page", j.GetProperty("source").GetString());
            Assert.Equal(1024, cfg.PageCapacityWh);
            Assert.Equal(learned, _store.GetMeta(StationApi.LearnedKey));
        }
    }

    [Fact]
    public async Task Put_when_file_unwritable_returns_500_capacity_save_and_leaves_memory_unchanged()
    {
        var blocked = Path.Combine(_dir, "blocked-dir");
        Directory.CreateDirectory(blocked);
        // A directory at capacity.json makes AtomicJsonFile.Write fail with IOException / UnauthorizedAccessException.
        Directory.CreateDirectory(CapacityFile.PathOf(blocked));

        var (cfg, svc, api, _) = Create(c => c.Type = "EL100V2", dataDir: blocked);
        using (svc)
        {
            var r = await api.HandleAsync(Req("PUT", Route, """{"capacityWh":2048}""", Host, XStation), CancellationToken.None);
            Assert.Equal(500, r.Status);
            var j = Json(r);
            Assert.Equal("capacity-save", j.GetProperty("code").GetString());
            Assert.NotEmpty(j.GetProperty("text").GetString()!);
            Assert.Null(cfg.PageCapacityWh);
            Assert.Equal(1024, cfg.EffectiveCapacityWh);
        }
    }

    [Fact]
    public async Task Get_now_on_AC500_emits_null_capacityWh()
    {
        var (_, svc, api, _) = Create(c => c.Type = "AC500");
        using (svc)
        {
            var r = await api.HandleAsync(Req("GET", "/api/now", null, Host), CancellationToken.None);
            Assert.Equal(200, r.Status);
            Assert.Equal(JsonValueKind.Null, Json(r).GetProperty("capacityWh").ValueKind);
        }
    }
}
