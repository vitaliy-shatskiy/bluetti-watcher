using BluettiWatcher.Http;
using BluettiWatcher.Io;
using static BluettiWatcher.Tests.Fx;

namespace BluettiWatcher.Tests;

/// <summary>design.md §4 Station identity, a station picked from the cloud account: saved with no address, read by the cloud.</summary>
public sealed class SetupCloudStationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bluetti-cloudpick-test-" + Guid.NewGuid().ToString("N"));
    private readonly CannedHandler _http = new();
    private readonly ManualClock _clock = new(T0);
    private readonly List<string> _log = [];

    public SetupCloudStationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        _http.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private void Log(string line) { lock (_log) _log.Add(line); }

    private FirstRunWorld World() => new(_dir, _http, _clock, Log);

    [Fact]
    public async Task A_listed_model_saved_without_an_address_is_read_by_the_cloud_and_survives_a_restart()
    {
        var ct = TestContext.Current.CancellationToken;
        FirstRunWorld.SignIn(new StationConfig { DataDir = _dir }, T0);
        const string Account = """{"msgCode":0,"data":[{"sn":"SN-EP500","model":"EP500"},{"sn":"SN-Z","model":"Z1000"},{"sn":"SN-300","model":"AC300"}]}""";
        using (var w = World())
        {
            // A first run whose account holds no AC200PL: the setup card waits.
            _http.Json(Account);
            await w.Service.PollAsync(ct);
            Assert.Equal("setup", (await w.SendAsync("GET", "/api/health")).Body.GetProperty("sources").GetString());
            w.Store.SetMeta(StationApi.LearnedKey, "0.9;1700000000");

            // Before any list, and a model the list did not hold: refused, nothing saved.
            var (status, refused) = await w.SendAsync("PUT", "/api/setup/station", """{"model":"AC300"}""");
            Assert.Equal((400, PageCodes.StationNotListed), (status, refused.GetProperty("code").GetString()));
            _http.Json(Account);
            Assert.Equal(200, (await w.SendAsync("POST", "/api/setup/cloud-devices")).Status);
            (status, refused) = await w.SendAsync("PUT", "/api/setup/station", """{"model":"AC180"}""");
            Assert.Equal((400, PageCodes.StationNotListed), (status, refused.GetProperty("code").GetString()));
            Assert.False(File.Exists(StationFile.PathOf(_dir)));
            long generation = w.Config.ChoiceGeneration;

            // A model the Bluetooth tables do not know is saved all the same; the old station's state goes.
            var (saved, body) = await w.SendAsync("PUT", "/api/setup/station", """{"model":"Z1000"}""");
            Assert.Equal((200, "", "Z1000"), (saved, body.GetProperty("address").GetString(), body.GetProperty("model").GetString()));
            Assert.Equal("", w.Store.GetMeta(StationApi.LearnedKey));
            Assert.True(w.Config.ChoiceGeneration > generation);

            // Another listed model: a station change again. The cloud reads it from the next poll, no restart.
            w.Store.SetMeta(StationApi.LearnedKey, "0.8;1700003600");
            (saved, body) = await w.SendAsync("PUT", "/api/setup/station", """{"model":"AC300"}""");
            Assert.Equal((200, "", "AC300"), (saved, body.GetProperty("address").GetString(), body.GetProperty("model").GetString()));
            Assert.Equal(new StationIdentity("", "AC300"), StationFile.Read(_dir, Log));
            Assert.Equal(new StationIdentity("", "AC300"), w.Config.Station);
            Assert.Equal("", w.Store.GetMeta(StationApi.LearnedKey));
            Assert.Null(w.Cloud.KnownSerial);
            Assert.Equal("on", (await w.SendAsync("GET", "/api/health")).Body.GetProperty("sources").GetString());
            _http.Json(Account);
            _http.Json(FirstRunWorld.LastAlive(_clock, "64"));
            await w.Service.PollAsync(ct);
            Assert.Equal(64, w.Service.LastAccepted?.Soc);
            Assert.Contains(_http.Calls, c => c.Body.Contains("SN-300", StringComparison.Ordinal));
        }

        // A restart: station.json with no address still names the station.
        using var restarted = World();
        Assert.Equal(new StationIdentity("", "AC300"), restarted.Config.Station);
        Assert.Equal("on", (await restarted.SendAsync("GET", "/api/health")).Body.GetProperty("sources").GetString());
        Assert.DoesNotContain(_log, l => l.Contains("SN-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_scanned_address_saved_for_the_cloud_picked_model_keeps_what_was_learned()
    {
        var c = new ScanConnector();
        c.Heard.Add(ScanConnector.Station(0xAABBCCDDEE01, "AC3002438012345"));
        c.Heard.Add(ScanConnector.Station(0xAABBCCDDEE02, "AC1802438012345"));
        using var http = new CannedHandler();
        using var w = new SourcesWorld(scanConnector: c, config: cfg => cfg.Mac = null,
            cloudReader: cfg => new BluettiCloudReader(cfg, http, new ManualClock(T0), _ => { }));
        FirstRunWorld.SignIn(w.Config, T0);
        http.Json("""{"msgCode":0,"data":[{"sn":"SN-300","model":"AC300"}]}""");
        Assert.Equal(("AC300", "ok"), await SetupCloudDevicesTests.ListAsync(w));
        Assert.Equal(200, (await w.SendAsync(SourcesWorld.Req("PUT", "/api/setup/station", """{"model":"AC300"}"""))).Status);
        w.Store.SetMeta(StationApi.LearnedKey, "0.8;1700003600");

        // The same model found over Bluetooth later: its address is saved, nothing learned is reset.
        Assert.Equal(200, (await w.SendAsync(SourcesWorld.Req("POST", "/api/setup/scan"))).Status);
        Assert.Equal(200, (await w.SendAsync(SourcesWorld.Req("PUT", "/api/setup/station", """{"address":"AA:BB:CC:DD:EE:01","model":"AC300"}"""))).Status);
        Assert.Equal(new StationIdentity("AA:BB:CC:DD:EE:01", "AC300"), w.Config.Station);
        Assert.Equal("0.8;1700003600", w.Store.GetMeta(StationApi.LearnedKey));

        // Another model is another station: reset.
        Assert.Equal(200, (await w.SendAsync(SourcesWorld.Req("PUT", "/api/setup/station", """{"address":"AA:BB:CC:DD:EE:02","model":"AC180"}"""))).Status);
        Assert.Equal("", w.Store.GetMeta(StationApi.LearnedKey));
    }

    [Fact]
    public async Task A_cloud_pick_after_a_scanned_station_resets_it_so_another_address_of_the_model_keeps_nothing_of_the_first()
    {
        var c = new ScanConnector();
        c.Heard.Add(ScanConnector.Station(0xAABBCCDDEE01, "AC3002438012345"));
        c.Heard.Add(ScanConnector.Station(0xAABBCCDDEE02, "AC3002438054321"));
        using var http = new CannedHandler();
        using var w = new SourcesWorld(scanConnector: c, config: cfg => cfg.Mac = null,
            cloudReader: cfg => new BluettiCloudReader(cfg, http, new ManualClock(T0), _ => { }));
        FirstRunWorld.SignIn(w.Config, T0);
        Assert.Equal(200, (await w.SendAsync(SourcesWorld.Req("POST", "/api/setup/scan"))).Status);
        Assert.Equal(200, (await w.SendAsync(SourcesWorld.Req("PUT", "/api/setup/station", """{"address":"AA:BB:CC:DD:EE:01","model":"AC300"}"""))).Status);
        w.Store.SetMeta(StationApi.LearnedKey, "0.9;1700000000");

        // The account's AC300 may be another AC300 than the one at 01: what 01 taught goes.
        http.Json("""{"msgCode":0,"data":[{"sn":"SN-300","model":"AC300"}]}""");
        Assert.Equal(("AC300", "ok"), await SetupCloudDevicesTests.ListAsync(w));
        Assert.Equal(200, (await w.SendAsync(SourcesWorld.Req("PUT", "/api/setup/station", """{"model":"AC300"}"""))).Status);
        Assert.Equal("", w.Store.GetMeta(StationApi.LearnedKey));

        // A scan then names its address: the cloud-picked station keeps what it learned (A10), never what 01 taught.
        w.Store.SetMeta(StationApi.LearnedKey, "0.8;1700003600");
        Assert.Equal(200, (await w.SendAsync(SourcesWorld.Req("PUT", "/api/setup/station", """{"address":"AA:BB:CC:DD:EE:02","model":"AC300"}"""))).Status);
        Assert.Equal(new StationIdentity("AA:BB:CC:DD:EE:02", "AC300"), w.Config.Station);
        Assert.Equal("0.8;1700003600", w.Store.GetMeta(StationApi.LearnedKey));
    }

    [Fact]
    public async Task A_sign_out_or_a_sign_in_to_another_account_forgets_the_last_list()
    {
        var ct = TestContext.Current.CancellationToken;
        using var http = new CannedHandler();
        using var w = new SourcesWorld(config: cfg => cfg.Mac = null,
            cloudReader: cfg => new BluettiCloudReader(cfg, http, new ManualClock(T0), _ => { }));
        const string Account = """{"msgCode":0,"data":[{"sn":"SN-300","model":"AC300"}]}""";

        // Signed out (the sign-out route's call): the old account's list no longer names a station to save.
        FirstRunWorld.SignIn(w.Config, T0);
        http.Json(Account);
        Assert.Equal(("AC300", "ok"), await SetupCloudDevicesTests.ListAsync(w));
        await w.CloudReader!.ReplaceTokenAsync(null, ct);
        var (status, body) = await w.SendAsync(SourcesWorld.Req("PUT", "/api/setup/station", """{"model":"AC300"}"""));
        Assert.Equal((400, PageCodes.StationNotListed), (status, body.GetProperty("code").GetString()));

        // Signed in to another account (the sign-in's call): the same.
        FirstRunWorld.SignIn(w.Config, T0);
        http.Json(Account);
        Assert.Equal(("AC300", "ok"), await SetupCloudDevicesTests.ListAsync(w));
        await w.CloudReader.ReplaceTokenAsync(new CloudToken("A-2", "R-2", "bearer", 2678400, T0.ToUnixTimeSeconds()), ct);
        (status, body) = await w.SendAsync(SourcesWorld.Req("PUT", "/api/setup/station", """{"model":"AC300"}"""));
        Assert.Equal((400, PageCodes.StationNotListed), (status, body.GetProperty("code").GetString()));
        Assert.False(File.Exists(StationFile.PathOf(w.Dir)));
    }
}