using System.Text.Json;
using BluettiWatcher.Io;

namespace BluettiWatcher.Tests;

/// <summary>docs/api.md: every switch and setup write and the scan need the write guard; bad input is 400 with a stable code, nothing saved.</summary>
public sealed class SetupApiGuardTests
{
    [Fact]
    public async Task Unguarded_is_403_and_bad_input_or_an_unscanned_address_is_400()
    {
        var c = new ScanConnector();
        c.Heard.Add(ScanConnector.Station(0xAABBCCDDEE01, "AC200PL2438012345"));
        using var w = new SourcesWorld(scanConnector: c);

        // No X-Station: 1 header: refused before anything runs.
        Assert.Equal(403, (await w.SendAsync(SourcesWorld.Req("PUT", "/api/reading-sources/cloud", """{"enabled":false}""", guarded: false))).Status);
        Assert.Equal(403, (await w.SendAsync(SourcesWorld.Req("POST", "/api/setup/scan", guarded: false))).Status);
        Assert.Equal(403, (await w.SendAsync(SourcesWorld.Req("PUT", "/api/setup/station", """{"address":"AA:BB:CC:DD:EE:01","model":"AC200PL"}""", guarded: false))).Status);
        Assert.Equal(403, (await w.SendAsync(SourcesWorld.Req("DELETE", "/api/setup/station", guarded: false))).Status);
        Assert.Equal(0, c.Scans);
        Assert.Null(w.Config.PageEnabled);

        async Task Refused(string method, string path, string body, string code)
        {
            var (status, answer) = await w.SendAsync(SourcesWorld.Req(method, path, body));
            Assert.Equal((400, code), (status, answer.GetProperty("code").GetString()));
            Assert.False(string.IsNullOrEmpty(answer.GetProperty("text").GetString()));
        }

        await Refused("PUT", "/api/reading-sources/radio", """{"enabled":true}""", "source-unknown");
        await Refused("PUT", "/api/reading-sources/cloud", "{torn", "setup-body");
        await Refused("PUT", "/api/reading-sources/cloud", """{"enabled":"no"}""", "setup-body");
        Assert.Null(w.Config.PageEnabled);
        Assert.False(File.Exists(ReadingSourceFile.PathOf(w.Dir)));

        // Before any scan, every address is unscanned; then one the scan did not return still is.
        await Refused("PUT", "/api/setup/station", """{"address":"AA:BB:CC:DD:EE:01","model":"AC200PL"}""", "station-not-scanned");
        Assert.Equal(200, (await w.SendAsync(SourcesWorld.Req("POST", "/api/setup/scan"))).Status);
        await Refused("PUT", "/api/setup/station", """{"address":"AA:BB:CC:DD:EE:02","model":"AC200PL"}""", "station-not-scanned");
        await Refused("PUT", "/api/setup/station", """{"address":"not-a-mac","model":"AC200PL"}""", "station-address");
        await Refused("PUT", "/api/setup/station", """{"address":"AA:BB:CC:DD:EE:01","model":"AC9999"}""", "station-model");
        await Refused("PUT", "/api/setup/station", """[1,2]""", "setup-body");
        Assert.False(File.Exists(StationFile.PathOf(w.Dir)));
        Assert.Null(w.Config.PageStation);

        // The known models for a manual pick: GET, no guard needed.
        var models = (await w.SendAsync(SourcesWorld.Req("GET", "/api/setup/models", guarded: false))).Body;
        Assert.Contains("AC200PL", models.EnumerateArray().Select(m => m.GetString()));
        Assert.Equal(JsonValueKind.Array, models.ValueKind);
    }
}
