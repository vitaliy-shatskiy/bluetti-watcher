using System.Net;
using BluettiWatcher.Io;
using static BluettiWatcher.Tests.Fx;

namespace BluettiWatcher.Tests;

/// <summary>design.md §4 First-run setup, the cloud's list: POST /api/setup/cloud-devices on canned cloud answers.</summary>
public sealed class SetupCloudDevicesTests
{
    internal static async Task<(string Models, string? State)> ListAsync(SourcesWorld w)
    {
        var (status, body) = await w.SendAsync(SourcesWorld.Req("POST", "/api/setup/cloud-devices"));
        Assert.Equal(200, status);
        return (string.Join(",", body.GetProperty("models").EnumerateArray().Select(m => m.GetString())), body.GetProperty("state").GetString());
    }

    [Fact]
    public async Task The_list_holds_each_model_once_with_its_state_one_cloud_call_per_15_seconds_and_403_unguarded()
    {
        using var http = new CannedHandler();
        var clock = new ManualClock(T0);
        using var w = new SourcesWorld(cloudReader: cfg => new BluettiCloudReader(cfg, http, clock, _ => { }) { KnownSerial = "SN-OLD" });
        File.Delete(w.Config.CloudTokenFile);

        // Signed out: answered at once, no cloud call.
        Assert.Equal(("", "signed-out"), await ListAsync(w));
        Assert.Empty(http.Calls);
        Assert.Equal(403, (await w.SendAsync(SourcesWorld.Req("POST", "/api/setup/cloud-devices", guarded: false))).Status);
        Assert.Equal(405, (await w.SendAsync(SourcesWorld.Req("GET", "/api/setup/cloud-devices"))).Status);

        // Each model once, in the account's order: two of one model, a model with the cloud's suffix, one the Bluetooth
        // tables do not know, a device with no model. The station's serial stays as it was.
        FirstRunWorld.SignIn(w.Config, T0);
        http.Json("""{"msgCode":0,"data":[{"sn":"SN-1","model":"AC180"},{"sn":"SN-2","model":"Z1000"},{"sn":"SN-3","model":"ac180"},{"sn":"SN-4","model":"AC200PL-AC200PL"},{"sn":"SN-5"}]}""");
        Assert.Equal(("AC180,Z1000,AC200PL", "ok"), await ListAsync(w));
        Assert.Single(http.Calls);
        Assert.Equal("SN-OLD", w.CloudReader!.KnownSerial);

        // Asked again within 15 s: the same answer, no call.
        clock.Now = T0.AddSeconds(14);
        Assert.Equal(("AC180,Z1000,AC200PL", "ok"), await ListAsync(w));
        Assert.Single(http.Calls);

        // 15 s on: the cloud refuses, an empty list and failed, logged once.
        clock.Now = T0.AddSeconds(15);
        http.Json("""{"msgCode":0}""", HttpStatusCode.InternalServerError);
        Assert.Equal(("", "failed"), await ListAsync(w));
        Assert.Equal(2, http.Calls.Count);
        Assert.Single(w.Lines, l => l.StartsWith("setup: the cloud's device list failed", StringComparison.Ordinal));

        // An account with no device: ok and empty.
        clock.Now = T0.AddSeconds(30);
        http.Json("""{"msgCode":0,"data":[]}""");
        Assert.Equal(("", "ok"), await ListAsync(w));
        Assert.Equal(3, http.Calls.Count);
        Assert.All(http.Calls, c => Assert.Equal((HttpMethod.Get, "https://gw.bluettipower.com/api/bluiotdata/ha/v2/devices"), (c.Method, c.Url)));
        Assert.DoesNotContain(w.Lines, l => l.Contains("SN-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failed_list_is_not_given_again_and_try_again_asks_the_cloud_at_once()
    {
        using var http = new CannedHandler();
        var clock = new ManualClock(T0);
        using var w = new SourcesWorld(cloudReader: cfg => new BluettiCloudReader(cfg, http, clock, _ => { }));
        FirstRunWorld.SignIn(w.Config, T0);

        http.Json("""{"msgCode":0}""", HttpStatusCode.InternalServerError);
        Assert.Equal(("", "failed"), await ListAsync(w));
        clock.Now = T0.AddSeconds(5);
        http.Json("""{"msgCode":0,"data":[{"sn":"SN-1","model":"AC180"}]}""");
        Assert.Equal(("AC180", "ok"), await ListAsync(w));
        Assert.Equal(2, http.Calls.Count);
    }
}
