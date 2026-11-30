using System.Globalization;
using System.Text.Json;
using BluettiWatcher.DtekWatcher;
using BluettiWatcher.Storage;
using static BluettiWatcher.Tests.DtekWatcher.Dx;

namespace BluettiWatcher.Tests.DtekWatcher;

/// <summary>The 30-day history on its own meta key (design.md §11 rule 12).</summary>
public sealed class DtekWatcherHistoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bluetti-watcher-test-" + Guid.NewGuid().ToString("N"));
    private readonly StationStore _store;
    private readonly ManualClock _clock = new(At("2026-10-07 12:00"));
    private readonly FakeSource _source = new();

    public DtekWatcherHistoryTests()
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
        var c = Config(queues: ["A"]);
        c.Site = false;
        return new(new StationConfig { DataDir = _dir, DtekWatcher = c }, () => _source, new DtekStore(_store), _clock, _ => { });
    }

    private Dictionary<string, string> Saved() =>
        JsonSerializer.Deserialize(_store.GetMeta("dtekWatcherHistory")!, StationJson.Default.ListDtekDay)!
            .ToDictionary(d => DtekTime.DateOf(d.Start, Kyiv).ToString("dd.MM", CultureInfo.InvariantCulture), d => d.Queues["A"]);

    // design.md §11 DTEK module, rule 12
    [Fact]
    public async Task A_taken_in_schedule_replaces_its_dates_and_drops_days_older_than_30()
    {
        _store.SetMeta("dtekWatcher", JsonSerializer.Serialize(new DtekSnapshot { SourceUrl = Config().DatasetUrl }, StationJson.Default.DtekSnapshot));
        _store.SetMeta("dtekWatcherHistory", JsonSerializer.Serialize(new List<DtekDay> { Day("2026-09-06", ("A", "5:0")), Day("2026-09-07", ("A", "6:0")) }, StationJson.Default.ListDtekDay));
        using (var w = Watcher())
        {
            Assert.True(await w.TickAsync(CancellationToken.None));
            // 06.09 is 31 Kyiv days back: gone at load; 07.09 is 30 back: kept
            Assert.Equal(["07.09", "07.10", "08.10"], Saved().Keys);
            // a newer update of 08.10 replaces that date; 09.10 comes in
            _clock.Now = At("2026-10-07 12:31");
            _source.Dataset = () => FakeSource.Data(Updated("2026-10-07 12:20", "2026-10-07 12:25", "dataset", Day("2026-10-08", ("A", "3-4:0")), Day("2026-10-09", ("A", "7:0"))));
            Assert.True(await w.TickAsync(CancellationToken.None));
            var saved = Saved();
            Assert.Equal(["07.09", "07.10", "08.10", "09.10"], saved.Keys);
            Assert.Equal(Cells("3-4:0"), saved["08.10"]);
            Assert.Equal(Cells("18-21:0"), saved["07.10"]);   // a date the new schedule lacks keeps its last version
        }
        // a day later 07.09 is 31 days back: the next schedule taken in drops it
        _clock.Now = At("2026-10-08 12:00");
        using var again = Watcher();
        _source.Dataset = () => FakeSource.Data(Updated("2026-10-08 11:00", "2026-10-08 11:05", "dataset", Day("2026-10-08", ("A", "1:0")), Day("2026-10-09", ("A", "2:0"))));
        Assert.True(await again.TickAsync(CancellationToken.None));
        var later = Saved();
        Assert.Equal(["07.10", "08.10", "09.10"], later.Keys);
        Assert.Equal(Cells("1:0"), later["08.10"]);
    }

    // design.md §11 DTEK module, rule 12
    [Theory]
    [InlineData("missing")]
    [InlineData("unreadable")]
    [InlineData("entries")]
    public async Task A_bad_or_missing_history_loads_the_sound_entries_and_keeps_the_snapshot(string kind)
    {
        using (var first = Watcher()) Assert.True(await first.TickAsync(CancellationToken.None));
        var good = JsonSerializer.Serialize(Day("2026-10-05", ("A", "11-12:0")), StationJson.Default.DtekDay);
        string history = kind switch
        {
            "missing" => "null",
            "unreadable" => "{[not json",
            // a sound day, a wrong-typed one, one with 23 cells, one 8 days ahead, one off a Kyiv midnight
            _ => "[" + good + """,{"start":"x","queues":{"A":"000000000000000000000000"}}"""
                + "," + JsonSerializer.Serialize(new DtekDay { Start = DayStart("2026-10-04"), Queues = new() { ["A"] = new string('0', 23) } }, StationJson.Default.DtekDay)
                + "," + JsonSerializer.Serialize(Day("2026-10-15", ("A", "1:0")), StationJson.Default.DtekDay)
                + "," + JsonSerializer.Serialize(new DtekDay { Start = DayStart("2026-10-03") + 6 * 3600, Queues = new() { ["A"] = Cells("1:0") } }, StationJson.Default.DtekDay) + "]",
        };
        _store.SetMeta("dtekWatcherHistory", history);
        string snapshot = _store.GetMeta("dtekWatcher")!;

        using var w = Watcher();
        var v = w.View(false, null);
        // every other saved field is kept: the schedule in use, its source, the queue followed, the dataset's validator
        Assert.Equal(("ok", "dataset", "07.10.2026 11:43", "A"), (v.State, v.Source, v.Update, v.Queue));
        Assert.Equal("\"v1\"", w.DatasetETag);
        Assert.Equal(snapshot, _store.GetMeta("dtekWatcher"));
        var starts = v.Planned.Select(p => p.Start).ToList();
        Assert.Contains(At("2026-10-07 17:00"), starts);
        if (kind == "entries") Assert.Equal(At("2026-10-05 10:00"), starts[0]);
        else Assert.Equal(At("2026-10-07 17:00"), starts[0]);
        Assert.DoesNotContain(At("2026-10-04 00:00"), starts);
        Assert.DoesNotContain(At("2026-10-15 00:00"), starts);
        Assert.DoesNotContain(At("2026-10-03 00:00"), starts);
    }

    // design.md §11 DTEK module, rules 12, 30: a history with no source to match belongs to no known source
    [Theory]
    [InlineData("unreadable")]
    [InlineData("fresh")]
    public async Task Load_NoSourceUrlWithAHistory_DropsTheHistoryOnce(string kind)
    {
        using (var first = Watcher()) Assert.True(await first.TickAsync(CancellationToken.None));
        _store.SetMeta("dtekWatcherHistory", JsonSerializer.Serialize(new List<DtekDay> { Day("2026-10-05", ("A", "11-12:0")) }, StationJson.Default.ListDtekDay));
        _store.SetMeta("dtekWatcher", kind == "unreadable" ? "{[not json" : "{}");
        var logs = new List<string>();
        var c = Config(queues: ["A"]);
        c.Site = false;
        using var w = new DtekWatcherService(new StationConfig { DataDir = _dir, DtekWatcher = c }, () => _source, new DtekStore(_store), _clock, logs.Add);
        Assert.DoesNotContain(At("2026-10-05 10:00"), w.View(false, null).Planned.Select(p => p.Start));
        Assert.Single(logs, l => l.Contains("history", StringComparison.Ordinal));
    }
}
