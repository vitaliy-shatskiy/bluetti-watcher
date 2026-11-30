using BluettiWatcher.Http;
using BluettiWatcher.Io;
using BluettiWatcher.Io.Ble;
using static BluettiWatcher.Tests.Fx;

namespace BluettiWatcher.Tests;

/// <summary>design.md §4 Station identity: the station saved on the page is the one every consumer reads.</summary>
public sealed class SetupStationTests
{
    private const ulong NewStation = 0xAABBCCDDEE01;

    [Fact]
    public async Task A_saved_station_becomes_the_identity_and_resets_the_old_stations_state()
    {
        var ct = TestContext.Current.CancellationToken;
        // The old station: config.json's AC180, encrypted, with a saved cloud serial and a learned efficiency.
        byte[] body = [1, 4, 0x11, 0x22, 0x33, 0x44];
        int sum = body.Sum(b => b);
        byte[] challenge = [(byte)'*', (byte)'*', .. body, unchecked((byte)(sum >> 8)), unchecked((byte)sum)];
        var c = new ScanConnector { Open = () => new BleOpen(new ScriptedLink(_ => [challenge]), null) };
        c.Heard.Add(ScanConnector.Station(NewStation, "AC3002438012345"));
        using var http = new CannedHandler();
        var clock = new ManualClock(T0);
        using var w = new SourcesWorld(store =>
            {
                store.SetMeta(CloudBackfill.SerialKey, "AC180;SN-OLD");
                store.SetMeta(StationApi.LearnedKey, "0.9;1700000000");
            }, c, cfg => { cfg.Mac = "11:22:33:44:55:66"; cfg.Type = "AC180"; },
            cfg => new BluettiCloudReader(cfg, http, clock, _ => { }) { KnownSerial = "SN-OLD" });
        Assert.Null(await w.BleReader.ReadAsync(ct));
        Assert.True(w.BleReader.StationEncrypted);
        Assert.Equal(0x112233445566UL, c.Address);
        long generation = w.Config.ChoiceGeneration;

        Assert.Equal(200, (await w.SendAsync(SourcesWorld.Req("POST", "/api/setup/scan"))).Status);
        var (status, saved) = await w.SendAsync(SourcesWorld.Req("PUT", "/api/setup/station", """{"address":"aa:bb:cc:dd:ee:01","model":"AC300"}"""));
        Assert.Equal(200, status);
        Assert.Equal(("AA:BB:CC:DD:EE:01", "AC300"), (saved.GetProperty("address").GetString(), saved.GetProperty("model").GetString()));

        // station.json, the identity, the generation; config.json's values stay as they were.
        var identity = new StationIdentity("AA:BB:CC:DD:EE:01", "AC300");
        Assert.Equal(identity, StationFile.Read(w.Dir, w.Log));
        Assert.Equal(identity, w.Config.Station);
        Assert.Equal(("11:22:33:44:55:66", "AC180"), (w.Config.Mac, w.Config.Type));
        Assert.True(w.Config.ChoiceGeneration > generation);
        Assert.Equal("AC300", (await w.SendAsync(SourcesWorld.Req("GET", "/api/now"))).Body.GetProperty("type").GetString());

        // The old station's state is gone: encrypted flag, cloud serial (in memory and saved), learned efficiency.
        Assert.False(w.BleReader.StationEncrypted);
        Assert.Null(w.CloudReader!.KnownSerial);
        Assert.Equal("", w.Store.GetMeta(CloudBackfill.SerialKey));
        Assert.Equal("", w.Store.GetMeta(StationApi.LearnedKey));
        Assert.Null(CloudBackfill.SavedSerial(w.Store, "AC180"));

        // Polled from the next poll, no restart: Bluetooth opens the new address, the cloud matches the new model.
        c.Open = () => new BleOpen(null, "not found");
        await w.BleReader.ReadAsync(ct);
        Assert.Equal(NewStation, c.Address);
        await File.WriteAllTextAsync(w.Config.CloudTokenFile, $$"""{"access_token":"A-1","refresh_token":"R-1","token_type":"bearer","expires_in":2678400,"created_at":{{T0.ToUnixTimeSeconds()}}}""", ct);
        http.Json("""{"msgCode":0,"data":[{"sn":"SN-180","model":"AC180"},{"sn":"SN-300","model":"AC300"}]}""");
        http.Json("{}");
        await w.CloudReader.ReadAsync(ct);
        Assert.Contains(http.Calls, call => call.Body.Contains("SN-300", StringComparison.Ordinal));
        Assert.DoesNotContain(http.Calls, call => call.Body.Contains("SN-180", StringComparison.Ordinal));

        // Deleted: config.json applies again.
        var (deleted, _) = await w.SendAsync(SourcesWorld.Req("DELETE", "/api/setup/station"));
        Assert.Equal(204, deleted);
        Assert.False(File.Exists(StationFile.PathOf(w.Dir)));
        Assert.Equal(new StationIdentity("11:22:33:44:55:66", "AC180"), w.Config.Station);

        // A first run (no mac, not signed in): nothing can poll and nothing was switched off, so the page shows the setup card.
        Assert.Equal("on", (await w.HealthAsync()).GetProperty("sources").GetString());
        w.Config.Mac = null;
        File.Delete(w.Config.CloudTokenFile);
        Assert.Equal("setup", (await w.HealthAsync()).GetProperty("sources").GetString());
    }

    /// <summary>config.json's AC180 with a saved cloud serial and a learned efficiency; a scan that hears the AC300.</summary>
    private static SourcesWorld OldStation(CannedHandler http, ScanConnector c) =>
        new(store =>
            {
                store.SetMeta(CloudBackfill.SerialKey, "AC180;SN-OLD");
                store.SetMeta(StationApi.LearnedKey, "0.9;1700000000");
            }, c, cfg => { cfg.Mac = "11:22:33:44:55:66"; cfg.Type = "AC180"; },
            cfg => new BluettiCloudReader(cfg, http, new ManualClock(T0), _ => { }) { KnownSerial = "SN-OLD" });

    [Fact]
    public async Task Saving_the_same_station_again_or_deleting_none_keeps_what_was_learned()
    {
        var c = new ScanConnector();
        c.Heard.Add(ScanConnector.Station(NewStation, "AC3002438012345"));
        using var http = new CannedHandler();
        using var w = OldStation(http, c);

        // DELETE with no station.json: config.json's station stays the one read.
        Assert.Equal(204, (await w.SendAsync(SourcesWorld.Req("DELETE", "/api/setup/station"))).Status);
        Assert.Equal(("AC180;SN-OLD", "0.9;1700000000", "SN-OLD"), (w.Store.GetMeta(CloudBackfill.SerialKey), w.Store.GetMeta(StationApi.LearnedKey), w.CloudReader!.KnownSerial));

        // A new station resets; the same one saved again (any case) keeps what was learned since.
        Assert.Equal(200, (await w.SendAsync(SourcesWorld.Req("POST", "/api/setup/scan"))).Status);
        Assert.Equal(200, (await w.SendAsync(SourcesWorld.Req("PUT", "/api/setup/station", """{"address":"AA:BB:CC:DD:EE:01","model":"AC300"}"""))).Status);
        Assert.Equal("", w.Store.GetMeta(StationApi.LearnedKey));
        w.Store.SetMeta(StationApi.LearnedKey, "0.8;1700003600");
        w.Store.SetMeta(CloudBackfill.SerialKey, "AC300;SN-300");
        Assert.Equal(200, (await w.SendAsync(SourcesWorld.Req("PUT", "/api/setup/station", """{"address":"aa:bb:cc:dd:ee:01","model":"AC300"}"""))).Status);
        Assert.Equal(("AC300;SN-300", "0.8;1700003600"), (w.Store.GetMeta(CloudBackfill.SerialKey), w.Store.GetMeta(StationApi.LearnedKey)));
    }

    [Fact]
    public async Task The_drain_reads_no_history_from_before_the_last_station_change()
    {
        var c = new ScanConnector();
        c.Heard.Add(ScanConnector.Station(NewStation, "AC3002438012345"));
        using var http = new CannedHandler();
        using var w = OldStation(http, c);
        long now = T0.ToUnixTimeSeconds();
        Assert.Equal(now - w.Config.RateWindowMin * 60L, w.Service.DrainFrom(now));

        w.Clock.Now = T0.AddMinutes(10);
        Assert.Equal(200, (await w.SendAsync(SourcesWorld.Req("POST", "/api/setup/scan"))).Status);
        Assert.Equal(200, (await w.SendAsync(SourcesWorld.Req("PUT", "/api/setup/station", """{"address":"AA:BB:CC:DD:EE:01","model":"AC300"}"""))).Status);
        long changed = T0.AddMinutes(10).ToUnixTimeSeconds();
        Assert.Equal(changed, w.Service.DrainFrom(changed + 1800));
        Assert.Equal(changed + 7200 - w.Config.RateWindowMin * 60L, w.Service.DrainFrom(changed + 7200));   // a window past the change is the whole window

        // Kept over a restart: a new service over the same database starts the window there too.
        using var restarted = new StationService(w.Config, new QueueReader(), w.Actions, w.Hibernator, new FixedFlag(Decision.FlagView.Normal), w.Store, w.Clock, w.Log);
        Assert.Equal(changed, restarted.DrainFrom(changed + 1800));
    }
}
