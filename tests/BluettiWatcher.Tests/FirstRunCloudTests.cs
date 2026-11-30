using System.Net;
using static BluettiWatcher.Tests.Fx;

namespace BluettiWatcher.Tests;

/// <summary>
/// design.md §4 First-run setup over the cloud: no station.json, no mac, signed in. The cloud module's problem comes from
/// the cloud's state and its last device list; a device list without the model looked for waits for the setup card.
/// </summary>
public sealed class FirstRunCloudTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bluetti-firstrun-test-" + Guid.NewGuid().ToString("N"));
    private readonly CannedHandler _http = new();
    private readonly ManualClock _clock = new(T0);
    private readonly StationConfig _cfg;
    private readonly List<string> _log = [];

    public FirstRunCloudTests()
    {
        Directory.CreateDirectory(_dir);
        _cfg = new StationConfig { DataDir = _dir };
    }

    public void Dispose()
    {
        _http.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private void Log(string line) { lock (_log) _log.Add(line); }

    private FirstRunWorld World() => new(_dir, _http, _clock, Log, _cfg);

    [Fact]
    public async Task An_account_without_the_default_model_keeps_the_setup_card_and_counts_no_miss()
    {
        var ct = TestContext.Current.CancellationToken;
        FirstRunWorld.SignIn(_cfg, T0);
        _http.Json("""{"msgCode":0,"data":[{"sn":"SN-EP500","model":"EP500"}]}""");
        using var w = World();
        Assert.True(_cfg.StationUnset);
        var (rawBefore, _) = w.Store.Counts();

        for (int i = 0; i < 5; i++)
        {
            _clock.Now = T0.AddMinutes(i);
            Assert.Equal(_cfg.PollSec, await w.Service.PollAsync(ct));
        }

        Assert.Equal(PageCodes.SourceNoDevice, w.CloudProblem?.Code);
        Assert.Contains("AC200PL", w.CloudProblem?.Text, StringComparison.Ordinal);
        Assert.Single(_http.Calls);   // one device list; then nothing is read until the setup card names a station
        var health = (await w.SendAsync("GET", "/api/health")).Body;
        Assert.Equal("setup", health.GetProperty("sources").GetString());
        Assert.Equal((0, false), (health.GetProperty("misses").GetInt32(), health.GetProperty("silent").GetBoolean()));
        var (rawAfter, _) = w.Store.Counts();
        Assert.Equal(rawBefore, rawAfter);   // no miss row
        Assert.Equal((0, false), (w.Service.State.Misses, w.Service.State.Silent));
    }

    [Theory]
    [InlineData(null, "AC200PL")]   // the default model, no type in config.json
    [InlineData("EP500", "EP500")]  // the configured model
    public async Task An_account_holding_the_model_looked_for_reads_as_before(string? type, string model)
    {
        var ct = TestContext.Current.CancellationToken;
        if (type is not null) _cfg.Type = type;
        FirstRunWorld.SignIn(_cfg, T0);
        _http.Json($$"""{"msgCode":0,"data":[{"sn":"SN-1","model":"{{model}}"}]}""");
        _http.Json(FirstRunWorld.LastAlive(_clock, "71"));
        using var w = World();

        await w.Service.PollAsync(ct);

        Assert.Equal(71, w.Service.LastAccepted?.Soc);
        Assert.Null(w.CloudProblem);
        Assert.Equal("on", ((await w.SendAsync("GET", "/api/health")).Body).GetProperty("sources").GetString());
    }

    [Fact]
    public async Task A_configured_model_missing_from_the_account_is_a_miss_as_before()
    {
        var ct = TestContext.Current.CancellationToken;
        _cfg.Type = "AC300";
        FirstRunWorld.SignIn(_cfg, T0);
        _http.Json("""{"msgCode":0,"data":[{"sn":"SN-EP500","model":"EP500"}]}""");
        using var w = World();

        await w.Service.PollAsync(ct);

        Assert.Null(w.CloudProblem);
        Assert.Equal(1, w.Service.State.Misses);
        Assert.Equal("on", ((await w.SendAsync("GET", "/api/health")).Body).GetProperty("sources").GetString());
    }

    [Fact]
    public async Task The_cloud_modules_problem_is_the_cloud_state_signed_out_or_sign_in_needed()
    {
        var ct = TestContext.Current.CancellationToken;
        _cfg.ReadingSource = ReadingSource.Cloud;
        using var w = World();
        Assert.Equal(("signed-out", w.Cloud.Status().Detail), w.CloudProblem);

        // A day-old pair whose refresh the server refuses: sign-in-needed, named by the module as by the cloud card.
        FirstRunWorld.SignIn(_cfg, T0.AddDays(-2));
        _http.Json("""{"error":"invalid_grant"}""", HttpStatusCode.BadRequest);
        await w.Cloud.KeepAliveAsync(ct);
        Assert.Equal("sign-in-needed", w.Cloud.Status().State);
        Assert.Equal(("sign-in-needed", w.Cloud.Status().Detail), w.CloudProblem);
    }

    [Theory]
    [InlineData(null)]          // no switch saved, the config's default
    [InlineData("bluetooth")]   // switched off on the page
    [InlineData("")]            // every source off on the page
    public void CloudProblem_SignedOutAndSwitchedOff_IsSignedOutWhateverTheSwitch(string? pageOn)
    {
        if (pageOn is not null) _cfg.PageEnabled = pageOn.Length == 0 ? [] : [pageOn];
        using var w = World();

        Assert.Equal("signed-out", w.CloudProblem?.Code);
    }
}
