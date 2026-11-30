using System.Text.Json;
using BluettiWatcher.Decision;
using BluettiWatcher.Storage;
using BluettiWatcher.Tray;
using static BluettiWatcher.Tests.Fx;

namespace BluettiWatcher.Tests;

/// <summary>design.md §4 No station: every source switched off; the service runs without a station and acts on nothing.</summary>
public sealed class NoStationModeTests
{
    /// <summary>A cut that has gone silent, and a wake task armed by the hibernation before it.</summary>
    private static void CutAndArmed(StationStore store)
    {
        store.SaveState(new StationState { Cut = true, CutSince = T0.AddHours(-1), Grid = BluettiWatcher.Decision.Grid.Off, Misses = 5, Silent = true, SilentSince = T0.AddMinutes(-10), LastSoc = 40, LastAt = T0.AddMinutes(-15) });
        store.SetMeta("wake", JsonSerializer.Serialize(new WakeState { Armed = true, WakeAt = T0.AddMinutes(30), HibernatedAt = T0.AddMinutes(-20) }, StationJson.Default.WakeState));
    }

    private static async Task AllOffAsync(SourcesWorld w)
    {
        Assert.Equal(200, (await w.SwitchAsync("bluetooth", false)).Status);
        Assert.Equal(200, (await w.SwitchAsync("cloud", false)).Status);
        Assert.True(w.Config.SourcesOff);
    }

    [Fact]
    public async Task All_off_makes_no_poll_no_alarm_and_health_says_sources_off()
    {
        using var w = new SourcesWorld(CutAndArmed);
        var ct = TestContext.Current.CancellationToken;
        Assert.True((await w.HealthAsync()).GetProperty("silent").GetBoolean());
        await AllOffAsync(w);
        var (raw, _) = w.Store.Counts();
        int events = w.Store.Events(0, long.MaxValue).Count;

        for (int i = 1; i <= 5; i++)
        {
            w.Clock.Now = T0.AddMinutes(i);
            Assert.Equal(w.Config.PollSec, await w.Service.PollAsync(ct));
        }

        Assert.Equal((0, 0), (w.Bluetooth.Reads, w.Cloud.Reads));   // no Bluetooth connection, no cloud call
        var (rawAfter, _) = w.Store.Counts();
        Assert.Equal(raw, rawAfter);   // no miss row
        Assert.Equal(events, w.Store.Events(0, long.MaxValue).Count);   // no silent or miss event
        Assert.Contains("disarm", w.WakeCalls);   // the armed wake task is disarmed
        Assert.False(w.Wake.Status.Armed);
        var health = await w.HealthAsync();
        Assert.Equal("off", health.GetProperty("sources").GetString());
        Assert.True(health.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, health.GetProperty("problem").ValueKind);
        Assert.False(health.GetProperty("silent").GetBoolean());
        Assert.Equal("off", health.GetProperty("readingSource").GetString());
        Assert.False(w.Service.State.Silent);
    }

    [Fact]
    public async Task All_off_runs_no_automatic_action_and_clears_the_cut()
    {
        using var w = new SourcesWorld(CutAndArmed);
        var ct = TestContext.Current.CancellationToken;
        Assert.True(w.Service.State.Cut);
        await AllOffAsync(w);
        Assert.False(w.Service.State.Cut);   // cleared at once, before any poll

        for (int i = 1; i <= 30; i++)
        {
            w.Clock.Now = T0.AddMinutes(i);
            await w.Service.PollAsync(ct);
        }
        Assert.Empty(w.Actions.Calls);   // no eco, no lift, no battery write
        Assert.Equal(0, w.Hibernator.Calls);   // no hibernation, no wake-keeper re-hibernation
        Assert.False(w.Service.State.Cut);

        // Manual modes still work.
        var change = await w.Service.SetModeAsync(ManualMode.Eco, ct);
        Assert.True(change.Ok);
        await w.Service.ApplyPendingAsync(ct);
        Assert.Equal(["eco"], w.Actions.Calls);

        // The tray: its own state, never stale, never a cut.
        var tray = TraySnapshot.From(w.Service.LastAccepted, w.Service.LastAcceptedAt, w.Service.State, null, null, w.Clock.GetLocalNow(), w.Config.MaxGapSec, w.Config.SourcesOff);
        Assert.True(tray.SourcesOff);
        Assert.False(tray.Stale);
        Assert.False(tray.Cut);
    }

    /// <summary>An outage schedule module that always shows <paramref name="view"/>.</summary>
    private sealed class FixedDtek(BluettiWatcher.DtekWatcher.DtekView view) : BluettiWatcher.DtekWatcher.IDtekWatcher
    {
        public Task RunAsync(CancellationToken ct) => Task.CompletedTask;
        public void AfterPoll(StationState state) { }
        public BluettiWatcher.DtekWatcher.DtekView View(bool cut, double? hoursLeft, double? hoursToHibernate = null) => view;
        public void Dispose() { }
    }

    [Fact]
    public async Task All_off_keeps_the_outage_schedule_and_its_planned_windows_in_api_now()
    {
        using var w = new SourcesWorld();
        var ct = TestContext.Current.CancellationToken;
        var window = new BluettiWatcher.DtekWatcher.DtekInterval(T0.AddHours(2), T0.AddHours(6), ["GPV4.1"]);
        using var dtek = new FixedDtek(BluettiWatcher.DtekWatcher.DtekView.Off() with { State = "ok", Planned = [window] });
        var api = new BluettiWatcher.Http.StationApi(w.Config, w.Service, w.Store, w.Clock, T0, dtek);
        await AllOffAsync(w);
        await w.Service.PollAsync(ct);

        var resp = await api.HandleAsync(SourcesWorld.Req("GET", "/api/now"), ct);
        Assert.Equal(200, resp.Status);
        var block = JsonElement.Parse(System.Text.Encoding.UTF8.GetString(resp.Body)).GetProperty("dtekWatcher");
        Assert.Equal("ok", block.GetProperty("state").GetString());
        var planned = Assert.Single(block.GetProperty("planned").EnumerateArray().ToArray());
        Assert.Equal((window.Start, window.End), (planned.GetProperty("start").GetDateTimeOffset(), planned.GetProperty("end").GetDateTimeOffset()));
    }

    [Fact]
    public async Task All_off_during_a_cut_gives_its_own_tray_text_and_no_mains_back_notice()
    {
        using var w = new SourcesWorld(CutAndArmed);
        TraySnapshot Tray() => TraySnapshot.From(w.Service.LastAccepted, w.Service.LastAcceptedAt, w.Service.State, null, null, w.Clock.GetLocalNow(), w.Config.MaxGapSec, w.Config.SourcesOff);
        var during = Tray();
        Assert.True(during.Cut);

        await AllOffAsync(w);
        var off = Tray();

        Assert.Null(TrayNotices.FromCut(during, off));   // the cut was cleared by the switch, not by mains coming back
        string text = TrayText.Tooltip(off, w.Clock.Zone);
        Assert.Equal([TrayText.SourcesOffLine, TrayText.NoStationLine, $"Mode: {off.Mode}"], text.Split('\n'));
        Assert.DoesNotContain("on battery", text, StringComparison.Ordinal);
        Assert.DoesNotContain("?", text, StringComparison.Ordinal);
    }
}
