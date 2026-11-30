using System.Text.Json;
using BluettiWatcher.DtekWatcher;
using BluettiWatcher.Storage;
using static BluettiWatcher.Tests.DtekWatcher.Dx;

namespace BluettiWatcher.Tests.DtekWatcher;

/// <summary>Format B: a root array of days, queues by number (design.md §11 rule 14).</summary>
public sealed class DtekWatcherEndpointFormatTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bluetti-watcher-test-" + Guid.NewGuid().ToString("N"));
    private readonly StationStore _store;
    private readonly ManualClock _clock = new(At("2026-10-07 12:00"));
    private readonly FakeSource _source = new();

    public DtekWatcherEndpointFormatTests()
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

    private DtekWatcherService Watcher(params string[] queues)
    {
        var c = Config(queues: queues);
        c.Site = false;
        return new(new StationConfig { DataDir = _dir, DtekWatcher = c }, () => _source, new DtekStore(_store), _clock, _ => { });
    }

    /// <summary>The live answer's shape (27.11.2026), moved to 07.10 and 08.10 and grown by a half-hour window, a window to midnight and another status.</summary>
    private const string Body = """
        [{"eventDate":"07.10.2026","queues":{"4.1":[{"shutdownHours":"06:00-09:00","from":"06:00","to":"09:00","status":1},{"from":"20:30","to":"00:00"}],
          "4.2":[{"shutdownHours":"10:00-11:00","from":"10:00","to":"11:00","status":2}]},"createdAt":"06.10.2026 22:20","scheduleApprovedSince":"07.10.2026 09:25"},
         {"eventDate":"08.10.2026","queues":{"4.1":[],"4.2":[{"from":"00:00","to":"01:30","status":1}]},"createdAt":"07.10.2026 11:50"}]
        """;

    // design.md §11 DTEK module, rule 14
    [Fact]
    public async Task A_root_array_reads_as_an_endpoint_schedule_with_GPV_names()
    {
        var r = DtekParser.ParseDataset(Body, "\"e1\"");
        Assert.Equal((DtekStatus.Ok, "", "\"e1\""), (r.Status, r.Detail, r.ETag));
        var s = r.Schedule!;
        Assert.Equal("endpoint", s.Source);
        // the latest scheduleApprovedSince wins over a later createdAt
        Assert.Equal(("07.10.2026 09:25", At("2026-10-07 09:25")), (s.Update, s.UpdateAt!.Value));
        Assert.Equal([DayStart("2026-10-07"), DayStart("2026-10-08")], s.Days.Select(d => d.Start));
        Assert.Equal(Cells("7-9:0 21:s 22-24:0"), s.Days[0].Queues["GPV4.1"]);
        Assert.Equal(Cells(), s.Days[0].Queues["GPV4.2"]);   // status 2: no outage
        Assert.Equal(Cells(), s.Days[1].Queues["GPV4.1"]);
        Assert.Equal(Cells("1:0 2:f"), s.Days[1].Queues["GPV4.2"]);
        // no scheduleApprovedSince anywhere: the latest createdAt
        var created = DtekParser.ParseDataset(Body.Replace("\"scheduleApprovedSince\":\"07.10.2026 09:25\"", "\"x\":1", StringComparison.Ordinal), null).Schedule!;
        Assert.Equal(("07.10.2026 11:50", At("2026-10-07 11:50")), (created.Update, created.UpdateAt!.Value));

        // taken in by the module: collected when read, the queue's windows shown, the 30-day plan from it
        _source.Dataset = () => DtekParser.ParseDataset(Body, "\"e1\"");
        using var w = Watcher("GPV4.1");
        Assert.True(await w.TickAsync(CancellationToken.None));
        var v = w.View(false, null);
        Assert.Equal(("ok", "endpoint", At("2026-10-07 12:00")), (v.State, v.Source, v.CollectedAt!.Value));
        Assert.Equal([new DtekQueueDays("GPV4.1", "06:00-09:00, 20:30-24:00", "no cuts")], v.Windows);
        Assert.Equal((At("2026-10-07 20:30"), At("2026-10-08 00:00")), (v.NextStart!.Value, v.NextEnd!.Value));
    }

    private static string One(string queues, string date = "07.10.2026") => "[{\"eventDate\":\"" + date + "\",\"queues\":{" + queues + "}}]";

    public static TheoryData<string, string> BadBodies() => new()
    {
        { "not json", "not JSON" },
        { "[]", "no days" },
        { "[1]", "eventDate" },
        { """[{"eventDate":"2026-10-07","queues":{"4.1":[]}}]""", "eventDate" },
        { """[{"eventDate":"07.10.2026"}]""", "without queues" },
        { One("\"4.1\":[]", "01.01.0001"), "out of range" },
        { One("\"4.1\":[]", "31.12.9999"), "out of range" },
        { One("\"4.1\":[]", "01.01.2101"), "out of range" },
        { One("\"4.1\":[{\"from\":\"06:15\",\"to\":\"09:00\"}]"), "half hour" },
        { One("\"4.1\":[{\"from\":\"09:00\",\"to\":\"06:00\"}]"), "not after" },
        { One("\"4.1\":[{\"from\":\"22:00\",\"to\":\"02:00\"}]"), "not after" },
        { One("\"4.1\":[{\"from\":\"06:00\"}]"), "half hour" },
        { One("\"4.1\":[{\"from\":\"06:00\",\"to\":\"07:00\",\"status\":\"1\"}]"), "status" },
        { One("\"4.1\":{\"from\":\"06:00\"}"), "no list" },
        { One("\"x.1\":[]"), "unknown queue" },
        { One("\"4.1\":[],\"GPV4.1\":[]"), "two queues" },
        { One(string.Join(',', Enumerable.Range(1, 25).Select(n => $"\"{n % 13 + 1}.{n / 13 + 1}\":[]"))), "over 24" },
        { "[" + One("\"4.1\":[]")[1..^1] + "," + One("\"4.1\":[]")[1..^1] + "]", "repeated" },
        { "[" + string.Join(',', Enumerable.Range(5, 5).Select(d => One("\"4.1\":[]", $"{d:00}.10.2026")[1..^1])) + "]", "over 4" },
    };

    // design.md §11 DTEK module, rules 6, 14, 19
    [Theory]
    [MemberData(nameof(BadBodies))]
    public async Task A_body_out_of_bounds_is_format_and_keeps_the_saved_schedule(string body, string reason)
    {
        var r = DtekParser.ParseDataset(body, "\"e2\"");
        Assert.Equal((DtekStatus.Format, (DtekSchedule?)null), (r.Status, r.Schedule));
        Assert.Contains(reason, r.Detail, StringComparison.Ordinal);

        // through the module, and a day outside 2 back to 7 ahead too: nothing is taken in
        foreach (var bad in new[] { body, One("\"4.1\":[]", "20.10.2026") })
        {
            using var w = Watcher("A");
            _clock.Now = At("2026-10-07 12:00");
            _source.Dataset = () => FakeSource.Data(TwoDays());
            Assert.True(await w.TickAsync(CancellationToken.None));
            string history = _store.GetMeta("dtekWatcherHistory")!;
            _clock.Now = At("2026-10-07 12:31");
            _source.Dataset = () => DtekParser.ParseDataset(bad, "\"e2\"");
            Assert.True(await w.TickAsync(CancellationToken.None));
            var v = w.View(false, null);
            Assert.Equal(("ok", "dataset", "failed"), (v.State, v.Source, v.DatasetState));
            Assert.Contains("dataset read failed (format)", v.Note, StringComparison.Ordinal);
            Assert.Equal("\"v1\"", w.DatasetETag);
            Assert.Equal(history, _store.GetMeta("dtekWatcherHistory"));
            Assert.Equal(2, JsonSerializer.Deserialize(history, StationJson.Default.ListDtekDay)!.Count);
            _store.SetMeta("dtekWatcher", "{}");   // the next round starts without a schedule
        }
    }
}
