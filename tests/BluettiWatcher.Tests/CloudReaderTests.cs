using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using BluettiWatcher.Decision;
using BluettiWatcher.Http;
using BluettiWatcher.Io;
using BluettiWatcher.Storage;
using static BluettiWatcher.Tests.Fx;

namespace BluettiWatcher.Tests;

/// <summary>Answers each request from a list of canned replies (or a function), and records every request.</summary>
internal sealed class CannedHandler : HttpMessageHandler
{
    public List<(HttpMethod Method, string Url, string? Auth, string Body)> Calls { get; } = [];
    public Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> Next { get; } = new();

    public void Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        Next.Enqueue((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }));

    public void Throw(Exception e) => Next.Enqueue((_, _) => throw e);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        Calls.Add((request.Method, request.RequestUri!.ToString(), request.Headers.TryGetValues("Authorization", out var a) ? a.Single() : null, body));
        if (Next.Count == 0) throw new InvalidOperationException("no canned reply left");
        return await Next.Dequeue()(request, cancellationToken);
    }
}

public sealed class CloudReaderTests : IDisposable
{
    private const string Access = "ACCESS-SECRET-7f3a";
    private const string Refresh = "REFRESH-SECRET-91bc";
    private const string Devices = "https://gw.bluettipower.com/api/bluiotdata/ha/v2/devices";
    private const string TokenUrl = "https://sso.bluettipower.com/oauth2/token";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bluetti-cloud-test-" + Guid.NewGuid().ToString("N"));
    private readonly CannedHandler _http = new();
    private readonly List<string> _log = [];
    private readonly ManualClock _clock = new(T0);

    public CloudReaderTests() => Directory.CreateDirectory(_dir);

    /// <summary>
    /// Every request of every test went through the canned handler (the reader's only client is built on it): each one is
    /// checked against the allow-list here (AC5), and every log line for tokens (AC8). xUnit fails the test on a throw here.
    /// </summary>
    public void Dispose()
    {
        try { AssertClean(); }
        finally
        {
            _cloud?.Dispose();
            _http.Dispose();
            if (File.Exists(TokenPath)) File.SetAttributes(TokenPath, FileAttributes.Normal);
            Directory.Delete(_dir, recursive: true);
        }
    }

    /// <summary>The two calls the cloud client may make (design.md §4 AC5).</summary>
    internal static bool Allowed(HttpMethod method, string url) =>
        (method == HttpMethod.Get && url == Devices) || (method == HttpMethod.Post && url is TokenUrl or PowerUrl or LastAlive);

    private const string LastAlive = "https://gw.bluettipower.com/api/bluiotdata/realtime/v1/getDeviceLastAlive";
    private const string PowerUrl = "https://gw.bluettipower.com/api/bluiotdata/dashboard/v2/getDevicePowerStatistics";

    [Fact]
    public void The_allow_list_refuses_any_other_call()
    {
        Assert.True(Allowed(HttpMethod.Get, Devices));
        Assert.True(Allowed(HttpMethod.Post, TokenUrl));
        Assert.False(Allowed(HttpMethod.Post, Devices));
        Assert.False(Allowed(HttpMethod.Get, TokenUrl));
        Assert.False(Allowed(HttpMethod.Post, "https://gw.bluettipower.com/api/bluiotdata/ha/v1/fulfillment"));
    }

    private string TokenPath => Path.Combine(_dir, "cloud-token.json");

    private StationConfig Config() => new() { DataDir = _dir };

    private void Token(long createdAt, long expiresIn = 2678400, string access = Access, string refresh = Refresh) =>
        File.WriteAllText(TokenPath, $$"""{"access_token":"{{access}}","refresh_token":"{{refresh}}","token_type":"bearer","expires_in":{{expiresIn}},"created_at":{{createdAt}}}""");

    private long Now => _clock.GetUtcNow().ToUnixTimeSeconds();

    private BluettiCloudReader? _cloud;

    /// <summary>One reader per test: its early-refresh hold lives across reads.</summary>
    private BluettiCloudReader Cloud => _cloud ??= new(Config(), _http, _clock, _log.Add) { KnownSerial = "SERIAL-1" };

    /// <summary>A device list holding one station of <paramref name="model"/> (read only for its serial).</summary>
    private static string ListAnswer(string model = "AC200PL-AC200PL") =>
        $$"""{"msgCode":0,"message":"OK","data":[{"sn":"SERIAL-1","online":"1","model":"{{model}}","stateList":[]}]}""";

    /// <summary>The cloud's answer to an expired access token.</summary>
    private const string Expired805 = """{"msgCode":805,"message":"token expired","data":null}""";

    private void AssertClean()
    {
        foreach (var line in _log)
        {
            Assert.DoesNotContain(Access, line, StringComparison.Ordinal);
            Assert.DoesNotContain(Refresh, line, StringComparison.Ordinal);
            Assert.DoesNotContain("NEW-ACCESS", line, StringComparison.Ordinal);
            Assert.DoesNotContain("NEW-REFRESH", line, StringComparison.Ordinal);
        }
        foreach (var c in _http.Calls)
            Assert.True(Allowed(c.Method, c.Url), $"{c.Method} {c.Url} is not allowed");
    }

    // design.md §4 AC4: a token pair the server issued is never thrown away
    [Fact]
    public async Task A_refreshed_token_that_cannot_be_written_is_used_and_saved_next_poll()
    {
        Token(Now - 2678400 + 86400);
        File.SetAttributes(TokenPath, FileAttributes.ReadOnly);   // the replace fails
        Refreshed();
        _http.Json(Alive());
        Assert.NotNull(await Cloud.ReadAsync(CancellationToken.None));
        Assert.Equal("NEW-ACCESS", _http.Calls[1].Auth);
        Assert.Contains(_log, l => l.Contains("could not be written", StringComparison.Ordinal));
        Assert.Equal(Access, TokenFile().GetProperty("access_token").GetString());

        File.SetAttributes(TokenPath, FileAttributes.Normal);
        _log.Clear();
        _clock.Now = T0.AddMinutes(1);
        _http.Json(Alive(soc: "70"));
        Assert.NotNull(await Cloud.ReadAsync(CancellationToken.None));
        Assert.Equal(3, _http.Calls.Count);   // no second refresh: the kept pair is fresh
        Assert.Equal("NEW-ACCESS", _http.Calls[2].Auth);
        var f = TokenFile();
        Assert.Equal("NEW-ACCESS", f.GetProperty("access_token").GetString());
        Assert.Equal("NEW-REFRESH", f.GetProperty("refresh_token").GetString());
        Assert.Contains(_log, l => l.Contains("written", StringComparison.Ordinal));
    }

    /// <summary>
    /// A live device-list answer for a station running on Bluetooth at a real charge, identifiers replaced: online "1", every
    /// value "0", sensor values as strings with their metadata beside them.
    /// </summary>
    private const string AllZeroAnswer = """
        {"appId":null,"msgId":"MSG-1","msgCode":0,"message":"OK","data":[{"sn":"SERIAL-1","online":"1","isBindByCurUser":"1","name":"Station","model":"AC200PL-AC200PL","supportNetwork":"1","stateList":[
        {"fnCode":"SetACECO","fnName":"AC ECO","fnValue":"0","fnType":"SWITCH","supportModeValues":[]},
        {"fnCode":"SetCtrlWorkMode","fnName":"Working mode","fnValue":"0","fnType":"SELECT","supportModeValues":[{"code":"workmode_0","name":"Mode 0"},{"code":"workmode_1","name":"Mode 1"}]},
        {"fnCode":"SetDCECO","fnName":"DC ECO","fnValue":"0","fnType":"SWITCH","supportModeValues":[]},
        {"fnCode":"SOC","fnName":"Battery Level","fnValue":"0","fnType":"SENSOR","supportModeValues":[],"sensorInfo":{"sensorType":"SensorDeviceClass.BATTERY","unit":"%"}},
        {"fnCode":"SetCtrlAc","fnName":"AC","fnValue":"0","fnType":"SWITCH","supportModeValues":[]},
        {"fnCode":"PVAllTotalPower","fnName":"Photovoltaics Input Power","fnValue":"0","fnType":"SENSOR","supportModeValues":[],"sensorInfo":{"sensorType":"SensorDeviceClass.POWER","unit":null}},
        {"fnCode":"GridAllTotalPower","fnName":"Grid Input Power","fnValue":"0","fnType":"SENSOR","supportModeValues":[],"sensorInfo":{"sensorType":"SensorDeviceClass.POWER","unit":null}},
        {"fnCode":"SetCtrlDc","fnName":"DC","fnValue":"0","fnType":"SWITCH","supportModeValues":[]},
        {"fnCode":"DCLoadAllTotalPower","fnName":"Direct Current Out Power","fnValue":"0","fnType":"SENSOR","supportModeValues":[],"sensorInfo":{"sensorType":"SensorDeviceClass.POWER","unit":null}},
        {"fnCode":"ACLoadAllTotalPower","fnName":"Alternating Current Out Power","fnValue":"0","fnType":"SENSOR","supportModeValues":[],"sensorInfo":{"sensorType":"SensorDeviceClass.POWER","unit":null}}]}],
        "error":null,"code":0}
        """;

    /// <summary>
    /// A live getDeviceLastAlive answer (identifiers replaced), its values substituted: raw JSON for each value, so a test
    /// may give a string, a number or null. <paramref name="at"/> is the station's local "yyyy-MM-dd HH:mm:ss".
    /// </summary>
    private static string AliveAnswer(string at, string soc = "\"100\"", string grid = "\"356\"", string acOut = "\"356\"", string pv = "\"0\"",
        string dc = "\"0\"", string acSwitch = "\"1\"", string allNull = "false", int msgCode = 0) => $$"""
        {"appId":null,"msgId":"MSG-1","msgCode":{{msgCode}},"message":"OK","data":{"allFieldIsNull":{{allNull}},"timestamp":"{{at}}","powerPvIn":{{pv}},"powerGridIn":{{grid}},
        "powerAcOut":{{acOut}},"powerDcOut":{{dc}},"powerFeedBack":"356","batterySoc":{{soc}},"acSwitch":{{acSwitch}},"dcSwitch":"0","pvSwitch":"0","gridSwitch":"1",
        "iotSession":"1","ac_line":null,"dc_line":null,"pv_line":"0","grid_line":"1","feedback_line":null,"pv_to_grid_line":null,"ac_icon":"1","dc_icon":"0","pv_icon":"0",
        "grid_icon":"1","longitude":null,"latitude":null,"packAverageTemp":null,"dsgEmptyTime":null,"chgFullTime":null,"batteryVoltage":null,"setCtrlPowerOn":null,
        "packHeatSwitch":null,"pvTotalEnergy":null,"dcTotalEnergy":null,"packCycle":null,"batterySoh":null,"workMode":3,"stormMode":null,"maxPowerPvIn":null,"packCapacity":null},
        "error":null,"code":0}
        """;

    /// <summary>The station's local time <paramref name="secondsAgo"/> before the test clock, in the clock's zone.</summary>
    private string LocalAgo(int secondsAgo) =>
        TimeZoneInfo.ConvertTime(_clock.GetUtcNow().AddSeconds(-secondsAgo), _clock.Zone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>A fresh live state (stamped now) with the values of the old device-list fixture.</summary>
    private string Alive(string soc = "71", string grid = "0", string? acOut = "169", string acSwitch = "1") =>
        AliveAnswer(LocalAgo(0), $"\"{soc}\"", $"\"{grid}\"", acOut is null ? "null" : $"\"{acOut}\"", acSwitch: $"\"{acSwitch}\"");

    private BluettiCloudReader WithHistory(StationStore store, CloudHistoryReader history) =>
        _cloud = new BluettiCloudReader(Config(), _http, _clock, _log.Add) { KnownSerial = "SERIAL-1", History = history, Store = store };

    // design.md §4 AC2: the live state comes from getDeviceLastAlive, numbers as strings
    [Fact]
    public async Task ReadAsync_FreshLastAlive_IsCloudReadingWithSocAndPowers()
    {
        Token(Now);
        _http.Json(AliveAnswer("2026-10-06 19:59:30"));   // T0 is 20:00 +03:00
        var r = await Cloud.ReadAsync(CancellationToken.None);
        Assert.Equal(new Reading(100, 356, 356, "CLOUD_MAINS", InDc: 0, OutDc: 0, Source: "cloud"), r);
        var call = Assert.Single(_http.Calls);
        Assert.Equal((HttpMethod.Post, LastAlive, Access), (call.Method, call.Url, call.Auth));
        Assert.Equal("""{"deviceSn":"SERIAL-1"}""", call.Body);
        Assert.Equal("", StationDecision.Check(r!, new StationState(), T0, Defaults()));
        Assert.Empty(_log);
    }

    // design.md §4 AC2: JSON numbers and nulls parse as strings do; a null power is an unknown value
    [Fact]
    public async Task ReadAsync_NumbersAndNulls_ParseToValuesAndNulls()
    {
        Token(Now);
        _http.Json(AliveAnswer("2026-10-06 19:59:30", soc: "64", grid: "\"0\"", acOut: "300", pv: "null", dc: "null", acSwitch: "1"));
        Assert.Equal(new Reading(64, 0, 300, "INVERTER_OUTPUT", Source: "cloud"), await Cloud.ReadAsync(CancellationToken.None));
    }

    // design.md §4 AC2b: at most cloudLiveMaxAgeSec off the clock, either way
    [Theory]
    [InlineData(120, true)]
    [InlineData(121, false)]
    [InlineData(-120, true)]
    [InlineData(-121, false)]
    public async Task ReadAsync_LastAliveAge_IsAcceptedWithinTheCap(int secondsAgo, bool accepted)
    {
        Token(Now);
        _http.Json(AliveAnswer(LocalAgo(secondsAgo)));
        Assert.Equal(accepted, await Cloud.ReadAsync(CancellationToken.None) is not null);
        Assert.Equal(120, new StationConfig().CloudLiveMaxAgeSec);
    }

    [Fact]
    public async Task ReadAsync_LastAliveAge_ComesFromTheConfig()
    {
        Token(Now);
        _cloud = new(new StationConfig { DataDir = _dir, CloudLiveMaxAgeSec = 600 }, _http, _clock, _log.Add) { KnownSerial = "SERIAL-1" };
        _http.Json(AliveAnswer(LocalAgo(590)));
        Assert.NotNull(await Cloud.ReadAsync(CancellationToken.None));
    }

    // The timestamp is the station's local time, read in the machine's zone
    [Fact]
    public async Task ReadAsync_Timestamp_IsReadInTheLocalZone()
    {
        Token(Now);
        _clock.Zone = TimeZoneInfo.CreateCustomTimeZone("t2", TimeSpan.FromHours(2), "t2", "t2");
        _http.Json(AliveAnswer("2026-10-06 18:59:30"));   // T0 is 17:00 UTC = 19:00 at +02:00
        Assert.NotNull(await Cloud.ReadAsync(CancellationToken.None));
        _clock.Zone = TimeZoneInfo.CreateCustomTimeZone("t3", TimeSpan.FromHours(3), "t3", "t3");
        _clock.Now = T0.AddMinutes(1);
        _http.Json(AliveAnswer("2026-10-06 18:59:30"));   // at +03:00 the same label is an hour old
        Assert.Null(await Cloud.ReadAsync(CancellationToken.None));
    }

    // design.md §4 AC2b: every field null is no live state: a plain miss without the history
    [Fact]
    public async Task ReadAsync_AllFieldIsNull_IsNoReading()
    {
        Token(Now);
        _http.Json(AliveAnswer("2026-10-06 19:59:30", allNull: "true"));
        Assert.Null(await Cloud.ReadAsync(CancellationToken.None));
        Assert.Equal("cloud: no live state from getDeviceLastAlive (every field null)", Assert.Single(_log));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"\"")]
    [InlineData("\"n/a\"")]
    public async Task ReadAsync_NoNumericSoc_IsNoReading(string soc)
    {
        Token(Now);
        _http.Json(AliveAnswer("2026-10-06 19:59:30", soc: soc));
        Assert.Null(await Cloud.ReadAsync(CancellationToken.None));
        Assert.StartsWith("cloud: no live state from getDeviceLastAlive", Assert.Single(_log), StringComparison.Ordinal);
    }

    // design.md §4 AC2b: a stale live state falls to the history's newest point
    [Fact]
    public async Task ReadAsync_StaleLastAlive_FallsToTheHistoryStandIn()
    {
        Token(Now);
        using var store = new StationStore(Path.Combine(_dir, "station.db"));
        using var history = new CloudHistoryReader(_http);
        WithHistory(store, history);
        _http.Json(AliveAnswer("2026-10-06 19:57:59"));   // 121 s old
        _http.Json(HistoryAnswer("2026-10-06 19:50", "2026-10-06 19:55"));
        var r = await new FallbackReader(new QueueReader(), Cloud).ReadAsync(CancellationToken.None);
        Assert.Equal(new Reading(64, 0, 300, "INVERTER_OUTPUT", Source: "cloud-history"), r! with { InDc = null, OutDc = null });
        Assert.Equal([LastAlive, PowerUrl], _http.Calls.Select(c => c.Url));
        Assert.Single(_log, l => l.StartsWith("cloud: no live state from getDeviceLastAlive (", StringComparison.Ordinal));
    }

    // The serial is learnt once from the device list (all zero for this station); the live state then comes from getDeviceLastAlive
    [Fact]
    public async Task ReadAsync_NoKnownSerial_ReadsTheDeviceListOnceForIt()
    {
        Token(Now);
        _cloud = new(Config(), _http, _clock, _log.Add);
        _http.Json(AllZeroAnswer);
        _http.Json(Alive());
        Assert.Equal(71, (await Cloud.ReadAsync(CancellationToken.None))?.Soc);
        _clock.Now = T0.AddMinutes(1);
        _http.Json(Alive(soc: "70"));
        Assert.Equal(70, (await Cloud.ReadAsync(CancellationToken.None))?.Soc);
        Assert.Equal([Devices, LastAlive, LastAlive], _http.Calls.Select(c => c.Url));
        Assert.Contains("SERIAL-1", _http.Calls[2].Body, StringComparison.Ordinal);
    }

    // design.md §4 AC2b: an all-zero live state is no live state: a plain miss, so a false 0 % is never a reading
    [Fact]
    public async Task ReadAsync_AllZeroLastAlive_IsNoReading()
    {
        Token(Now);
        _http.Json(AliveAnswer(LocalAgo(0), soc: "\"0\"", grid: "\"0\"", acOut: "\"0\""));
        Assert.Null(await Cloud.ReadAsync(CancellationToken.None));
        Assert.Equal("cloud: no live state from getDeviceLastAlive (all values zero)", Assert.Single(_log));
    }

    /// <summary>A history day (local labels "yyyy-MM-dd HH:mm" at +03:00) whose points are <paramref name="labels"/>: SOC 64 %, no grid, 300 W AC out.</summary>
    private static string HistoryAnswer(params string[] labels)
    {
        string Series(string title, string v) => $$"""{"title":"{{title}}","data":[{{string.Join(',', labels.Select(_ => v))}}]}""";
        string xs = string.Join(',', labels.Select(l => $"\"{l}\""));
        string ys = string.Join(',', Series("soc", "64"), Series("grid", "0"), Series("ac", "300"), Series("pv", "0"), Series("dc", "0"));
        return $$"""{"code":200,"msgCode":0,"message":"OK","data":{"chart_x":[{{xs}}],"chart_y":[{{ys}}]} }""";
    }

    // design.md §4 AC2b: no live state is replaced by the cloud history's newest point while it is fresh; the all-zero
    // device list still gives the serial
    [Fact]
    public async Task An_empty_live_state_reads_the_fresh_newest_history_point_as_cloud_history()
    {
        Token(Now);
        using var store = new StationStore(Path.Combine(_dir, "station.db"));
        using var history = new CloudHistoryReader(_http);
        _cloud = BluettiCloudReader.ForService(Config(), _http, _clock, _log.Add, store, history);
        _http.Json(AllZeroAnswer);
        _http.Json(AliveAnswer(LocalAgo(0), allNull: "true"));
        _http.Json(HistoryAnswer("2026-10-06 19:50", "2026-10-06 19:55"));   // T0 is 20:00 +03:00: the newest point is 5 min old
        var r = await new FallbackReader(new QueueReader(), Cloud).ReadAsync(CancellationToken.None);
        Assert.NotNull(r);
        Assert.Equal(new Reading(64, 0, 300, "INVERTER_OUTPUT", Source: "cloud-history"), r with { InDc = null, OutDc = null });
        Assert.Equal("", StationDecision.Check(r, new StationState(), T0, Config()));
        Assert.Equal([Devices, LastAlive, PowerUrl], _http.Calls.Select(c => c.Url));
        Assert.Contains(_log, l => l == "cloud: no live state from getDeviceLastAlive (every field null)");
    }

    // design.md §4 AC2b: an old history point is a plain miss (no reading, so no row with SOC 0), said once per outage
    [Fact]
    public async Task An_empty_live_state_with_an_old_history_point_is_a_miss_said_once()
    {
        Token(Now);
        using var store = new StationStore(Path.Combine(_dir, "station.db"));
        using var history = new CloudHistoryReader(_http);
        _cloud = BluettiCloudReader.ForService(Config(), _http, _clock, _log.Add, store, history);
        _http.Json(AllZeroAnswer);
        _http.Json(AliveAnswer(LocalAgo(0), allNull: "true"));
        _http.Json(HistoryAnswer("2026-10-06 19:35", "2026-10-06 19:40"));   // 20 min old
        Assert.Null(await Cloud.ReadAsync(CancellationToken.None));
        _clock.Now = T0.AddMinutes(1);
        _http.Json(AliveAnswer(LocalAgo(0), allNull: "true"));   // within 5 minutes of the last history call: no second one
        Assert.Null(await Cloud.ReadAsync(CancellationToken.None));
        Assert.Equal([Devices, LastAlive, PowerUrl, LastAlive], _http.Calls.Select(c => c.Url));
        Assert.Single(_log, l => l.Contains("no live state", StringComparison.Ordinal));
    }

    // design.md §4 AC9: a frozen cloud cache is a miss
    [Fact]
    public async Task An_unchanged_soc_under_load_off_mains_for_30_minutes_is_stale()
    {
        Token(Now);
        _http.Json(Alive(soc: "71"));
        Assert.NotNull(await Cloud.ReadAsync(CancellationToken.None));
        _clock.Now = T0.AddMinutes(29);
        _http.Json(Alive(soc: "71"));
        Assert.NotNull(await Cloud.ReadAsync(CancellationToken.None));
        _clock.Now = T0.AddMinutes(30);
        _http.Json(Alive(soc: "71"));
        Assert.Null(await Cloud.ReadAsync(CancellationToken.None));
        Assert.Contains("cloud reading stale", Assert.Single(_log), StringComparison.Ordinal);
        _clock.Now = T0.AddMinutes(31);
        _http.Json(Alive(soc: "70"));
        Assert.Equal(70, (await Cloud.ReadAsync(CancellationToken.None))?.Soc);
    }

    // design.md §4 AC9: the clock of an unchanged SOC starts when the station goes off mains under load, not when the SOC was first seen
    [Fact]
    public async Task A_soc_held_on_mains_is_not_stale_at_the_cut_and_its_clock_starts_there()
    {
        Token(Now);
        _http.Json(Alive(soc: "100", grid: "250"));
        Assert.NotNull(await Cloud.ReadAsync(CancellationToken.None));
        _clock.Now = T0.AddMinutes(45);
        _http.Json(Alive(soc: "100"));
        Assert.NotNull(await Cloud.ReadAsync(CancellationToken.None));   // the cut's first reading is accepted
        Assert.Empty(_log);
        _clock.Now = T0.AddMinutes(75);
        _http.Json(Alive(soc: "100"));
        Assert.Null(await Cloud.ReadAsync(CancellationToken.None));      // a frozen cache under load still is a miss
        Assert.Contains("unchanged for 30 min", Assert.Single(_log), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0", "99")]    // a light load may hold the SOC for long
    [InlineData("250", "169")] // on mains the SOC may hold at full
    public async Task An_unchanged_soc_on_mains_or_light_load_is_not_stale(string grid, string acLoad)
    {
        Token(Now);
        _http.Json(Alive(grid: grid, acOut: acLoad));
        Assert.NotNull(await Cloud.ReadAsync(CancellationToken.None));
        _clock.Now = T0.AddMinutes(45);
        _http.Json(Alive(grid: grid, acOut: acLoad));
        Assert.NotNull(await Cloud.ReadAsync(CancellationToken.None));
        Assert.Empty(_log);
    }

    [Fact]
    public async Task The_stale_limits_come_from_the_config()
    {
        Token(Now);
        _cloud = new(new StationConfig { DataDir = _dir, StaleLoadW = 50, StaleAfterMin = 5 }, _http, _clock, _log.Add) { KnownSerial = "SERIAL-1" };
        _http.Json(Alive(acOut: "60"));
        Assert.NotNull(await Cloud.ReadAsync(CancellationToken.None));
        _clock.Now = T0.AddMinutes(5);
        _http.Json(Alive(acOut: "60"));
        Assert.Null(await Cloud.ReadAsync(CancellationToken.None));
        Assert.Equal(100, new StationConfig().StaleLoadW);
        Assert.Equal(30, new StationConfig().StaleAfterMin);
    }

    // design.md §4 AC3: a torn or zeroed token file (a hard power loss) is named
    [Theory]
    [InlineData("")]
    [InlineData("\0\0\0\0")]
    [InlineData("{\"access_token\":\"ACC")]
    public async Task A_token_file_that_is_not_json_is_logged_as_such(string content)
    {
        await File.WriteAllTextAsync(TokenPath, content, TestContext.Current.CancellationToken);
        Assert.Null(await Cloud.ReadAsync(CancellationToken.None));
        Assert.Contains("token file is not JSON", Assert.Single(_log), StringComparison.Ordinal);
        Assert.Empty(_http.Calls);
    }

    // design.md §4 AC8
    [Fact]
    public void A_token_never_prints()
    {
        string s = new CloudToken(Access, Refresh, "bearer", 1, 2).ToString();
        Assert.DoesNotContain(Access, s, StringComparison.Ordinal);
        Assert.DoesNotContain(Refresh, s, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(long.MaxValue, 253_402_300_799L)]   // a lifetime past year 9999 ends at the last second there is
    [InlineData(long.MinValue, 0L)]                 // a lifetime before 1970 has ended
    [InlineData(3600L, 1_700_003_600L)]
    public void ExpiresAt_LifetimeOfAnySize_SaturatesInsteadOfOverflowing(long expiresIn, long expectedUnix)
    {
        var token = new CloudToken(Access, Refresh, "bearer", expiresIn, 1_700_000_000);
        Assert.Equal(expectedUnix, token.ExpiresAt.ToUnixTimeSeconds());
    }

    // design.md §4 AC2
    [Fact]
    public async Task A_station_on_battery_is_a_reading_from_the_cloud()
    {
        Token(Now);
        _http.Json(Alive());
        var r = await Cloud.ReadAsync(CancellationToken.None);
        Assert.Equal(new Reading(71, 0, 169, "INVERTER_OUTPUT", InDc: 0, OutDc: 0, Source: "cloud"), r);
        var call = Assert.Single(_http.Calls);
        Assert.Equal(Access, call.Auth);   // raw, no "Bearer"
        Assert.Equal("", StationDecision.Check(r!, new StationState(), T0, Defaults()));
        AssertClean();
    }

    // design.md §4 AC2, AC2a
    [Theory]
    [InlineData("250", "169", "1", "CLOUD_MAINS")]
    [InlineData("250", "0", "0", "CLOUD_MAINS")]
    [InlineData("0", "0", "1", null)]
    [InlineData("0", "169", "0", null)]
    public async Task The_mode_is_derived_or_unknown(string grid, string acLoad, string ctrlAc, string? mode)
    {
        Token(Now);
        _http.Json(Alive(grid: grid, acOut: acLoad, acSwitch: ctrlAc));
        var r = await Cloud.ReadAsync(CancellationToken.None);
        Assert.NotNull(r);
        Assert.Equal(mode, r.Mode);
        Assert.Equal(double.Parse(grid, CultureInfo.InvariantCulture), r.InAc);
        Assert.Equal(0, r.InDc);
        Assert.Equal(0, r.OutDc);
        AssertClean();
    }

    // design.md §4 AC2: a null AC output = OutAc null, and no derived inverter mode
    [Fact]
    public async Task No_ac_load_code_leaves_out_ac_null()
    {
        Token(Now);
        _http.Json(Alive(acOut: null));
        var r = await Cloud.ReadAsync(CancellationToken.None);
        Assert.NotNull(r);
        Assert.Null(r.OutAc);
        Assert.Null(r.Mode);
        Assert.Equal(71, r.Soc);
    }

    // design.md §4 AC3
    [Theory]
    [InlineData("stale")]
    [InlineData("msgCode")]
    [InlineData("soc-text")]
    [InlineData("soc-missing")]
    [InlineData("other-model")]
    [InlineData("http-500")]
    [InlineData("http-throws")]
    [InlineData("not-json")]
    public async Task A_bad_answer_is_a_miss_with_one_log_line(string kind)
    {
        Token(Now);
        switch (kind)
        {
            case "stale": _http.Json(AliveAnswer(LocalAgo(3600))); break;
            case "msgCode": _http.Json(AliveAnswer(LocalAgo(0), msgCode: 500)); break;
            case "soc-text": _http.Json(Alive(soc: "n/a")); break;
            case "soc-missing": _http.Json(AliveAnswer(LocalAgo(0), soc: "null")); break;
            case "other-model":   // the serial is looked up: no station of this type
                _cloud = new(Config(), _http, _clock, _log.Add);
                _http.Json(ListAnswer(model: "EB3A-EB3A"));
                break;
            case "http-500": _http.Json($$"""{"echo":"{{Access}}"}""", HttpStatusCode.InternalServerError); break;
            case "http-throws":   // no answer at all: tried once more
                _http.Throw(new HttpRequestException($"connection reset, token {Access}"));
                _http.Throw(new HttpRequestException($"connection reset, token {Access}"));
                break;
            case "not-json": _http.Json($"<html>{Access}</html>"); break;
        }
        Assert.Null(await Cloud.ReadAsync(CancellationToken.None));
        var line = Assert.Single(_log);
        Assert.StartsWith("cloud:", line, StringComparison.Ordinal);
        AssertClean();
    }

    private void Slow() =>
        _http.Next.Enqueue(async (_, ct) => { await Task.Delay(TimeSpan.FromSeconds(30), ct); return new HttpResponseMessage(HttpStatusCode.OK); });

    // design.md §4 AC3: 15 s cap; the live-state call is tried once more
    [Fact]
    public async Task A_slow_answer_is_a_miss()
    {
        Token(Now);
        Cloud.Timeout = TimeSpan.FromMilliseconds(200);
        Slow();
        Slow();
        Assert.Null(await Cloud.ReadAsync(CancellationToken.None));
        Assert.Contains("live state: timed out after 0.2 s, again on retry", Assert.Single(_log), StringComparison.Ordinal);
        Assert.Equal(2, _http.Calls.Count);
    }

    [Fact]
    public void The_cap_is_15_seconds() => Assert.Equal(TimeSpan.FromSeconds(15), Cloud.Timeout);

    [Theory]
    [InlineData("timeout", "timed out after 0.2 s")]
    [InlineData("http-throws", "HTTP failed")]
    public async Task A_live_state_call_with_no_answer_is_tried_once_more(string kind, string first)
    {
        Token(Now);
        Cloud.Timeout = TimeSpan.FromMilliseconds(200);
        if (kind == "timeout") Slow();
        else _http.Throw(new HttpRequestException($"connection reset, token {Access}"));
        _http.Json(Alive());
        Assert.Equal(71, (await Cloud.ReadAsync(CancellationToken.None))?.Soc);
        Assert.Equal([LastAlive, LastAlive], _http.Calls.Select(c => c.Url));
        Assert.Contains($"cloud: live state answered on the second try (first: {first}", Assert.Single(_log), StringComparison.Ordinal);
        AssertClean();
    }

    [Theory]
    [InlineData("http-500")]
    [InlineData("msgCode")]
    [InlineData("not-json")]
    public async Task An_answer_is_never_retried(string kind)
    {
        Token(Now);
        switch (kind)
        {
            case "http-500": _http.Json("""{"error":"server"}""", HttpStatusCode.InternalServerError); break;
            case "msgCode": _http.Json(AliveAnswer(LocalAgo(0), msgCode: 500)); break;
            case "not-json": _http.Json("<html></html>"); break;
        }
        _http.Json(Alive());   // a retry would read this
        Assert.Null(await Cloud.ReadAsync(CancellationToken.None));
        Assert.Single(_http.Calls);
    }

    // The caller's cancellation stops the read at once: never a retry, never a miss
    [Fact]
    public async Task A_cancelled_read_is_not_retried()
    {
        Token(Now);
        using var cts = new CancellationTokenSource();
        _http.Next.Enqueue(async (_, ct) =>
        {
            await cts.CancelAsync();
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        _http.Json(Alive());   // a retry would read this
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Cloud.ReadAsync(cts.Token));
        Assert.Single(_http.Calls);
        Assert.Empty(_log);
    }

    // The token refresh POST is never retried
    [Fact]
    public async Task A_refresh_with_no_answer_after_805_is_not_retried()
    {
        Token(Now);
        _http.Json(Expired805);
        _http.Throw(new HttpRequestException("connection reset"));
        Refreshed();   // a retry would read this
        Assert.Null(await Cloud.ReadAsync(CancellationToken.None));
        Assert.Equal([LastAlive, TokenUrl], _http.Calls.Select(c => c.Url));
        Assert.Contains("the token refresh HTTP failed", Assert.Single(_log), StringComparison.Ordinal);
    }

    // design.md §4 AC3: token file missing or unreadable
    [Theory]
    [InlineData(null)]
    [InlineData("{ not json")]
    [InlineData("""{"refresh_token":"x"}""")]
    public async Task No_usable_token_file_is_a_miss_and_no_call(string? content)
    {
        if (content is not null) await File.WriteAllTextAsync(TokenPath, content, TestContext.Current.CancellationToken);
        Assert.Null(await Cloud.ReadAsync(CancellationToken.None));
        Assert.Empty(_http.Calls);
        Assert.Contains("token", Assert.Single(_log), StringComparison.Ordinal);
    }

    private void Refreshed(string? refresh = "NEW-REFRESH") =>
        _http.Json(refresh is null
            ? """{"access_token":"NEW-ACCESS","token_type":"bearer","expires_in":2678400}"""
            : $$"""{"access_token":"NEW-ACCESS","refresh_token":"{{refresh}}","token_type":"bearer","expires_in":2678400}""");

    private JsonElement TokenFile() => JsonElement.Parse(File.ReadAllText(TokenPath));

    // design.md §4 AC4: early refresh, written atomically, the new token used
    [Fact]
    public async Task A_token_expiring_within_3_days_is_refreshed_first()
    {
        Token(Now - 2678400 + (2 * 86400));   // 2 days left
        Refreshed();
        _http.Json(Alive());
        Assert.NotNull(await Cloud.ReadAsync(CancellationToken.None));
        Assert.Equal(2, _http.Calls.Count);
        var post = _http.Calls[0];
        Assert.Equal(HttpMethod.Post, post.Method);
        Assert.Contains("grant_type=refresh_token", post.Body, StringComparison.Ordinal);
        Assert.Contains("refresh_token=" + Refresh, post.Body, StringComparison.Ordinal);
        Assert.Contains("client_id=HomeAssistant", post.Body, StringComparison.Ordinal);
        Assert.Equal("NEW-ACCESS", _http.Calls[1].Auth);
        var f = TokenFile();
        Assert.Equal("NEW-ACCESS", f.GetProperty("access_token").GetString());
        Assert.Equal("NEW-REFRESH", f.GetProperty("refresh_token").GetString());
        Assert.Equal(Now, f.GetProperty("created_at").GetInt64());
        Assert.Equal(2678400, f.GetProperty("expires_in").GetInt64());
        Assert.Single(Directory.GetFiles(_dir));   // no temp file left
        AssertClean();
    }

    [Fact]
    public async Task A_token_with_4_days_left_is_not_refreshed()
    {
        Token(Now - 2678400 + (4 * 86400));
        _http.Json(Alive());
        Assert.NotNull(await Cloud.ReadAsync(CancellationToken.None));
        Assert.Equal(LastAlive, Assert.Single(_http.Calls).Url);
    }

    // design.md §4 AC4: a refresh answer without a refresh token keeps the old one
    [Fact]
    public async Task A_refresh_without_a_new_refresh_token_keeps_the_old()
    {
        Token(Now - 2678400 + 3600);
        Refreshed(refresh: null);
        _http.Json(Alive());
        Assert.NotNull(await Cloud.ReadAsync(CancellationToken.None));
        Assert.Equal(Refresh, TokenFile().GetProperty("refresh_token").GetString());
        AssertClean();
    }

    // design.md §4 AC4: 805 = refresh once, retry once
    [Fact]
    public async Task Expired_805_refreshes_and_retries_once()
    {
        Token(Now);
        _http.Json(Expired805);
        Refreshed();
        _http.Json(Alive());
        var r = await Cloud.ReadAsync(CancellationToken.None);
        Assert.Equal(71, r?.Soc);
        Assert.Equal([LastAlive, TokenUrl, LastAlive], _http.Calls.Select(c => c.Url));
        Assert.Equal("NEW-ACCESS", _http.Calls[2].Auth);
        AssertClean();
    }

    [Fact]
    public async Task Expired_805_twice_is_a_miss_after_one_retry()
    {
        Token(Now);
        _http.Json(Expired805);
        Refreshed();
        _http.Json(Expired805);
        Assert.Null(await Cloud.ReadAsync(CancellationToken.None));
        Assert.Equal(3, _http.Calls.Count);
        Assert.Single(_log);
        AssertClean();
    }

    // design.md §4 AC4: a failed refresh after 805 = a miss, logged
    [Theory]
    [InlineData("""{"error":"invalid_grant"}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"token_type":"bearer"}""", HttpStatusCode.OK)]
    public async Task A_failed_refresh_after_805_is_a_miss(string body, HttpStatusCode status)
    {
        Token(Now);
        _http.Json(Expired805);
        _http.Json(body, status);
        Assert.Null(await Cloud.ReadAsync(CancellationToken.None));
        Assert.Contains("refresh", Assert.Single(_log), StringComparison.Ordinal);
        Assert.Equal(Access, TokenFile().GetProperty("access_token").GetString());
        AssertClean();
    }

    // design.md §4 AC4: a failed early refresh uses the current token; the next early try waits an hour
    [Fact]
    public async Task A_failed_early_refresh_reads_with_the_current_token_and_waits_an_hour()
    {
        Token(Now - 2678400 + 86400);
        var reader = Cloud;
        _http.Json("""{"error":"server"}""", HttpStatusCode.BadGateway);
        _http.Json(Alive());
        Assert.NotNull(await reader.ReadAsync(CancellationToken.None));
        Assert.Equal(Access, _http.Calls[1].Auth);
        Assert.Contains("refresh", Assert.Single(_log), StringComparison.Ordinal);

        _clock.Now = T0.AddMinutes(30);
        _http.Json(Alive(soc: "70"));   // a moving SOC: not stale (AC9)
        Assert.NotNull(await reader.ReadAsync(CancellationToken.None));
        Assert.Equal(3, _http.Calls.Count);   // no second POST within the hour

        _clock.Now = T0.AddMinutes(61);
        Refreshed();
        _http.Json(Alive(soc: "69"));
        Assert.NotNull(await reader.ReadAsync(CancellationToken.None));
        Assert.Equal(HttpMethod.Post, _http.Calls[3].Method);
        AssertClean();
    }

    // design.md §4 AC5: the only URLs in the client are the allowed ones
    [Fact]
    public void The_client_holds_only_the_allowed_urls()
    {
        var urls = typeof(BluettiCloudReader).GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(string)).Select(f => (string?)f.GetValue(null))
            .Where(v => v is not null && v.Contains("://", StringComparison.Ordinal)).Select(v => v!).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal([Devices, LastAlive, TokenUrl], urls);
    }

    // design.md §4 AC1
    [Fact]
    public async Task Bluetooth_answering_never_calls_the_cloud()
    {
        var bt = new QueueReader { Default = new Reading(50, 0, 100, "INVERTER_OUTPUT") };
        var cloud = new QueueReader { Default = new Reading(70, 0, 100, "INVERTER_OUTPUT") };
        var r = await new FallbackReader(bt, cloud).ReadAsync(CancellationToken.None);
        Assert.Equal(50, r?.Soc);
        Assert.Equal("bluetooth", r?.Source);
        Assert.Equal(0, cloud.Reads);
    }

    // design.md §4 AC2
    [Fact]
    public async Task Bluetooth_silent_falls_back_to_the_cloud()
    {
        var bt = new QueueReader();
        var cloud = new QueueReader { Default = new Reading(70, 0, 100, "INVERTER_OUTPUT") };
        var r = await new FallbackReader(bt, cloud).ReadAsync(CancellationToken.None);
        Assert.Equal(70, r?.Soc);
        Assert.Equal("cloud", r?.Source);
        Assert.Equal(1, cloud.Reads);
        Assert.Null(await new FallbackReader(bt, null).ReadAsync(CancellationToken.None));
    }

    // design.md §4 Cloud fallback: on when the token file exists, unless cloudEnabled is false
    [Fact]
    public void The_cloud_is_on_when_the_token_file_exists()
    {
        Assert.False(Config().CloudOn);
        Token(Now);
        Assert.True(Config().CloudOn);
        Assert.Equal(TokenPath, Config().CloudTokenFile);
        File.WriteAllText(Path.Combine(_dir, "config.json"), """{ "cloudEnabled": false }""");
        Assert.False(StationConfig.Load(["--data-dir", _dir]).CloudOn);
        File.WriteAllText(Path.Combine(_dir, "config.json"), """{ "cloudTokenPath": "C:\\x\\t.json" }""");
        Assert.Equal(@"C:\x\t.json", StationConfig.Load(["--data-dir", _dir]).CloudTokenFile);
    }

    // An account holding AC60P and AC60 with the station AC60: the exact model, wherever it stands in the list.
    [Theory]
    [InlineData("AC60P", "AC60")]
    [InlineData("AC60P-AC60P", "AC60-AC60")]
    public void The_exact_model_is_taken_before_a_longer_one(string longer, string exact)
    {
        using var doc = JsonDocument.Parse($$"""{"msgCode":0,"data":[{"sn":"SN-LONGER","model":"{{longer}}"},{"sn":"SN-EXACT","model":"{{exact}}"}]}""");
        Assert.Equal("SN-EXACT", BluettiCloudReader.Serial(doc.RootElement, "AC60"));
        Assert.Equal("SN-LONGER", BluettiCloudReader.Serial(doc.RootElement, "AC60P"));
        Assert.Equal("SN-LONGER", BluettiCloudReader.Serial(doc.RootElement, "AC6"));   // no exact one: the first that starts with it, as before
    }
}

/// <summary>design.md §4 AC6: the source of an accepted reading reaches the log and /api/health.</summary>
public sealed class CloudSourceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bluetti-source-test-" + Guid.NewGuid().ToString("N"));
    private readonly StationStore _store;
    private readonly QueueReader _reader = new();
    private readonly List<string> _log = [];
    private readonly ManualClock _clock = new(T0);
    private readonly StationService _service;
    private readonly StationApi _api;

    public CloudSourceTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new StationStore(Path.Combine(_dir, "station.db"));
        var cfg = new StationConfig { DataDir = _dir };
        _service = new StationService(cfg, _reader, new FakeActions(), new FakeHibernator(true), new FixedFlag(FlagView.Normal), _store, _clock, _log.Add);
        _api = new StationApi(cfg, _service, _store, _clock, T0);
    }

    public void Dispose()
    {
        _service.Dispose();
        _store.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private async Task<string?> LastSource()
    {
        var r = await _api.HandleAsync(new HttpRequest("GET", "/api/health", new Dictionary<string, string>(), new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Host"] = "127.0.0.1:18940" }, []), CancellationToken.None);
        Assert.Equal(200, r.Status);
        var p = JsonDocument.Parse(r.Body).RootElement.GetProperty("lastSource");
        return p.ValueKind == JsonValueKind.Null ? null : p.GetString();
    }

    [Fact]
    public async Task The_source_is_logged_and_in_health()
    {
        Assert.Null(await LastSource());
        _reader.Next.Enqueue(new Reading(60, 300, 100, "CLOUD_MAINS", Source: "cloud"));
        await _service.PollAsync(CancellationToken.None);
        Assert.Equal("cloud", await LastSource());
        Assert.Contains(_log, l => l.Contains("from the cloud", StringComparison.Ordinal));

        _log.Clear();
        _clock.Now = T0.AddMinutes(1);
        _reader.Next.Enqueue(new Reading(60, 300, 100, "BYPASS_OUTPUT_C", Source: "bluetooth"));
        await _service.PollAsync(CancellationToken.None);
        Assert.Equal("bluetooth", await LastSource());
        Assert.Contains(_log, l => l.Contains("from bluetooth", StringComparison.Ordinal));

        _log.Clear();
        _clock.Now = T0.AddMinutes(2);
        _reader.Next.Enqueue(new Reading(60, 300, 100, "BYPASS_OUTPUT_C", Source: "bluetooth"));
        await _service.PollAsync(CancellationToken.None);
        Assert.DoesNotContain(_log, l => l.Contains("bluetooth", StringComparison.Ordinal));   // Bluetooth again: no line per reading
    }

    [Fact]
    public async Task A_rejected_reading_names_its_source()
    {
        _reader.Next.Enqueue(new Reading(60, 300, 100, "CLOUD_MAINS", Source: "cloud"));
        await _service.PollAsync(CancellationToken.None);
        _clock.Now = T0.AddMinutes(1);
        _reader.Next.Enqueue(new Reading(10, 300, 100, "CLOUD_MAINS", Source: "cloud"));   // 50 points in a minute
        await _service.PollAsync(CancellationToken.None);
        Assert.Contains(_log, l => l.StartsWith("reading rejected", StringComparison.Ordinal) && l.Contains("cloud", StringComparison.Ordinal));
    }
}
