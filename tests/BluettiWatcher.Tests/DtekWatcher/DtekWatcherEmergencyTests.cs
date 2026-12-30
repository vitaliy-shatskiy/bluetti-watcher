using System.Text.Json.Nodes;
using BluettiWatcher.DtekWatcher;
using BluettiWatcher.Storage;
using static BluettiWatcher.Tests.DtekWatcher.Dx;

namespace BluettiWatcher.Tests.DtekWatcher;

/// <summary>design.md §11 rule 34: a schedule that is not in force (emergency outages, or stale) promises no return.</summary>
public sealed class DtekWatcherEmergencyTests : IDisposable
{
    private const string Announced = "За наказом НЕК Укренерго введені екстрені відключення електроенергії.\nГрафіки відключень при цьому не діють.";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bluetti-watcher-test-" + Guid.NewGuid().ToString("N"));
    private readonly StationStore _store;
    private readonly ManualClock _clock = new(At("2026-10-07 12:00"));
    private readonly FakeSource _source = new();
    private readonly List<string> _log = [];

    public DtekWatcherEmergencyTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new StationStore(Path.Combine(_dir, "station.db"));
    }

    public void Dispose()
    {
        _source.Dispose();
        _store.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private DtekWatcherService Watcher()
    {
        var c = Config(group: "A", queues: House);
        c.Site = false;
        return new(new StationConfig { DataDir = _dir, DtekWatcher = c }, () => _source, new DtekStore(_store), _clock, _log.Add);
    }

    /// <summary>One look at a wall time, then the view of a running cut with 10 hours of battery at 60 %.</summary>
    private async Task<DtekView> CutAt(DtekWatcherService w, string wall)
    {
        _clock.Now = At(wall);
        await w.TickAsync(CancellationToken.None);
        return w.View(true, 10, 9, 60);
    }

    private static DtekDatasetResult Answer(string collected, bool emergency, string update = "2026-10-07 11:43") =>
        FakeSource.Data(Updated(update, collected, "dataset", TwoDayCells())) with { Emergency = emergency };

    [Theory]
    [InlineData(Announced, true)]
    [InlineData("УВАГА! ЕКСТРЕНІ ВІДКЛЮЧЕННЯ. Графіки НЕ ДІЮТЬ", true)]
    [InlineData("Екстрені відключення. Плановий графік не діє.", true)]
    [InlineData("Екстрені відключення скасовано, діють графіки погодинних відключень.", false)]
    [InlineData("Екстрені відключення скасовано. Графіки відключень не діють, обмежень немає.", false)]
    [InlineData("За наказом НЕК Укренерго 27.12 діють стабілізаційні відключення електроенергії.", false)]
    [InlineData("Ми проводимо технічні роботи, деякі сервіси тимчасово недоступні та не діють", false)]
    [InlineData(null, false)]
    public void ParseDataset_AttentionText_TellsAnEmergencyOnlyWhenTheSchedulesAreNotInForce(string? text, bool emergency)
    {
        var root = JsonNode.Parse(Fixture("dataset.json"))!.AsObject();
        root["attention"] = text is null ? null : new JsonObject { ["text"] = text };
        var r = DtekParser.ParseDataset(root.ToJsonString(), null);
        Assert.Equal((DtekStatus.Ok, emergency), (r.Status, r.Emergency));
    }

    // The collector's own reading of the notices, where it gives one: it wins over the text; null = it cannot tell.
    [Theory]
    [InlineData("true", "Планові роботи", true)]
    [InlineData("false", Announced, false)]
    [InlineData("null", "Повідомлено про аварію або масові відключення. Графік може не діяти.", false)]
    [InlineData("null", Announced, false)]
    [InlineData("\"yes\"", Announced, false)]
    public void ParseDataset_MetaEmergency_WinsOverTheText(string flag, string text, bool emergency)
    {
        var root = JsonNode.Parse(Fixture("dataset.json"))!.AsObject();
        root["attention"] = new JsonObject { ["text"] = text };
        root["meta"] = new JsonObject { ["emergency"] = JsonNode.Parse(flag) };
        var r = DtekParser.ParseDataset(root.ToJsonString(), null);
        Assert.Equal((DtekStatus.Ok, emergency), (r.Status, r.Emergency));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"екстрені відключення не діють\"")]
    [InlineData("{\"text\":5}")]
    [InlineData("{\"text\":\"\\ud800 екстрені відключення не діють\"}")]
    public void ParseDataset_AttentionOfAnotherShape_KeepsTheSchedule(string attention)
    {
        var root = JsonNode.Parse(Fixture("dataset.json"))!.AsObject();
        root.Remove("attention");
        var r = DtekParser.ParseDataset("{\"attention\":" + attention + "," + root.ToJsonString()[1..], null);
        Assert.Equal((DtekStatus.Ok, false), (r.Status, r.Emergency));
        Assert.NotNull(r.Schedule);
    }

    [Fact]
    public async Task View_EmergencyInAPlannedWindow_PromisesNoReturnUntilItIsOver()
    {
        using var w = Watcher();
        _source.Datasets.Enqueue(Answer("2026-10-07 11:45", emergency: false));
        var before = await CutAt(w, "2026-10-07 12:00");
        _source.Datasets.Enqueue(Answer("2026-10-07 18:25", emergency: true));
        var on = await CutAt(w, "2026-10-07 18:30");   // A is planned off 17:00-21:00
        _source.Dataset = () => FakeSource.NotModified();
        var kept = await CutAt(w, "2026-10-07 19:00");
        using var restarted = Watcher();
        var saved = restarted.View(true, 10, 9, 60);
        _source.Datasets.Enqueue(Answer("2026-10-07 19:25", emergency: false));
        var over = await CutAt(w, "2026-10-07 19:30");

        Assert.False(before.Emergency);
        foreach (var e in new[] { on, kept, saved })
        {
            Assert.True(e.Emergency);
            Assert.Equal((null, "unknown", null, false), (e.Return, e.BatteryLasts, e.SocAtReturn, e.Overdue));
            Assert.NotNull(e.BatteryUntil);
        }
        Assert.False(over.Emergency);
        Assert.Equal((At("2026-10-07 21:00"), "yes"), (over.Return!.Value, over.BatteryLasts));
        Assert.Equal(["dtek watcher: emergency outages are announced: the schedules are not in force", "dtek watcher: emergency outages are no longer announced"],
            _log.Where(l => l.Contains("emergency", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task View_EmergencyNotConfirmedForADay_IsNoLongerClaimed()
    {
        using var w = Watcher();
        _source.Datasets.Enqueue(Answer("2026-10-07 11:45", emergency: true));
        _source.Dataset = () => FakeSource.NotModified();
        await CutAt(w, "2026-10-07 12:00");
        Assert.True((await CutAt(w, "2026-10-08 11:45")).Emergency);
        Assert.False((await CutAt(w, "2026-10-08 11:46")).Emergency);
    }

    [Fact]
    public async Task Apply_AnOlderAnswer_NeverBringsAnEmergencyBack()
    {
        using var w = Watcher();
        _source.Datasets.Enqueue(Answer("2026-10-07 11:45", emergency: false));
        await CutAt(w, "2026-10-07 12:00");
        _source.Datasets.Enqueue(Answer("2026-10-07 09:05", emergency: true, update: "2026-10-07 09:00"));   // a lagging mirror
        Assert.False((await CutAt(w, "2026-10-07 12:30")).Emergency);
    }

    // The state of 2.1.0 and older says nothing of an emergency: a 304 would hide one that is already announced.
    [Fact]
    public async Task Tick_StateSavedBeforeEmergenciesWereKept_AsksForTheWholeDataset()
    {
        using (var w = Watcher()) await CutAt(w, "2026-10-07 12:00");
        var saved = JsonNode.Parse(_store.GetMeta("dtekWatcher")!)!.AsObject();
        foreach (string k in saved.Select(p => p.Key).Where(k => k.StartsWith("emergency", StringComparison.OrdinalIgnoreCase)).ToList()) saved.Remove(k);
        _store.SetMeta("dtekWatcher", saved.ToJsonString());

        using var upgraded = Watcher();
        await CutAt(upgraded, "2026-10-07 12:30");
        await CutAt(upgraded, "2026-10-07 13:00");

        Assert.Equal(["dataset", "dataset", "dataset \"v1\""], _source.Asked);
    }

    [Fact]
    public async Task View_StaleScheduleInAPlannedWindow_PromisesNoReturn()
    {
        using var w = Watcher();
        _source.Datasets.Enqueue(Answer("2026-10-07 11:45", emergency: false));
        _source.Dataset = () => FakeSource.NotModified();
        await CutAt(w, "2026-10-07 12:00");
        var v = await CutAt(w, "2026-10-07 18:00");
        Assert.Equal(("stale", null, "unknown", null), (v.State, v.Return, v.BatteryLasts, v.SocAtReturn));
        Assert.Equal((At("2026-10-07 17:00"), At("2026-10-07 21:00")), (v.NextStart!.Value, v.PlannedReturn!.Value));   // the plan itself is still told
    }

    [Theory]
    [InlineData(DtekConfig.DefaultDatasetUrl, DtekConfig.DefaultHost, "https://www.dtek-krem.com.ua/ua/shutdowns")]
    [InlineData("https://raw.githubusercontent.com/uapowerguardkit/outage-data-ua/main/data/odesa.json", "www.dtek-oem.com.ua", "https://www.dtek-oem.com.ua/ua/shutdowns")]
    [InlineData("https://raw.githubusercontent.com/uapowerguardkit/outage-data-ua/main/data/volyn.json", DtekConfig.DefaultHost, "")]   // another region, its site not named
    public void View_SiteUrl_IsTheDistributorsPageWhenItIsKnown(string dataset, string host, string page)
    {
        var c = Config(queues: House);
        (c.DatasetUrl, c.Host) = (dataset, host);
        Assert.Equal(page, DtekOutlook.Compute(c, new DtekSnapshot(), false, null, _clock, Kyiv).SiteUrl);
    }
}
