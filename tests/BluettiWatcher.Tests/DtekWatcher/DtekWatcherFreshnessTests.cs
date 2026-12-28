using System.Net;
using System.Text;
using BluettiWatcher.DtekWatcher;
using BluettiWatcher.Storage;
using static BluettiWatcher.Tests.DtekWatcher.Dx;

namespace BluettiWatcher.Tests.DtekWatcher;

/// <summary>
/// design.md §11 DTEK module, rule 16: the public dataset is published again only when the schedule changes, so its age says
/// nothing; the collector's own last check (STATUS.md beside it) says whether the schedule still stands.
/// </summary>
public sealed class DtekWatcherFreshnessTests : IDisposable
{
    private const string Status = """
        | Регіон | Останній успішний парсинг | PNG у наявності | Оновлено PNG | Результат запуску |
        | --- | --- | ---: | ---: | --- |
        | [Київ](images/kyiv/) | 07.10.2026 13:20:07 | 532 | 0 | ✅ Без змін |
        | [Київська область](images/kyiv-region/) | 07.10.2026 13:25:03 | 100 | 0 | ✅ Без змін |
        | [Львівська область](images/lviv/) | 07.10.2026 13:21:01 | 100 | 0 | ✅ Без змін · розкладу на сьогодні немає |
        | [Одеська область](images/odesa/) | 07.10.2026 13:25:46 | 100 | 12 | ✅ Оновлено |
        | [Сумська область](images/sumy/) | 07.10.2026 09:55:44 | 100 | 0 | ❌ Не оновлено: збір даних |
        | [Полтавська область](images/poltava/) | soon | 100 | 0 | ✅ Без змін |
        | [Київська область](data/kyiv-region.json) | 🟢 07.10.2026 | 12 | 100/100 |
        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bluetti-watcher-test-" + Guid.NewGuid().ToString("N"));
    private readonly StationStore _store;
    private readonly ManualClock _clock = new(At("2026-10-07 12:00"));
    private readonly FakeSource _source = new();

    public DtekWatcherFreshnessTests()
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
        var c = Config(queues: House);
        c.Site = false;
        return new(new StationConfig { DataDir = _dir, DtekWatcher = c }, () => _source, new DtekStore(_store), _clock, _ => { });
    }

    private async Task<DtekView> TickAt(DtekWatcherService w, string wall)
    {
        _clock.Now = At(wall);
        await w.TickAsync(CancellationToken.None);
        return w.View(false, null);
    }

    private static DtekDatasetResult Checked(DtekDatasetResult r, string wall) => r with { CheckedAt = At(wall) };

    [Fact]
    public async Task An_unchanged_schedule_the_collector_keeps_checking_is_not_stale()
    {
        using var w = Watcher();
        await TickAt(w, "2026-10-07 12:00");   // published at 11:45
        _source.Dataset = () => Checked(FakeSource.NotModified(), "2026-10-07 15:25");
        var v = await TickAt(w, "2026-10-07 15:30");
        Assert.Equal(("ok", At("2026-10-07 11:45"), At("2026-10-07 15:25")), (v.State, v.CollectedAt!.Value, v.CheckedAt!.Value));
        Assert.DoesNotContain(v.Notes, n => string.Equals(n.Code, "dtek-stale", StringComparison.Ordinal));
        using var restarted = Watcher();   // the check is kept on disk
        v = restarted.View(false, null);
        Assert.Equal(("ok", At("2026-10-07 15:25")), (v.State, v.CheckedAt!.Value));
    }

    [Fact]
    public async Task A_collector_that_stopped_checking_still_makes_the_schedule_stale()
    {
        using var w = Watcher();
        await TickAt(w, "2026-10-07 12:00");
        _source.Dataset = () => Checked(FakeSource.NotModified(), "2026-10-07 13:00");
        Assert.Equal("ok", (await TickAt(w, "2026-10-07 14:30")).State);
        var v = await TickAt(w, "2026-10-07 15:01");
        Assert.Equal("stale", v.State);
        Assert.Contains("stale: last confirmed by the source 07.10.2026 13:00, over 90 min ago", v.Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_check_that_cannot_be_read_keeps_the_last_one_known()
    {
        using var w = Watcher();
        _source.Datasets.Enqueue(Checked(FakeSource.Data(TwoDays()), "2026-10-07 11:58"));
        await TickAt(w, "2026-10-07 12:00");
        _source.Dataset = () => FakeSource.NotModified();
        var v = await TickAt(w, "2026-10-07 13:28");
        Assert.Equal(("ok", At("2026-10-07 11:58")), (v.State, v.CheckedAt!.Value));
        Assert.Equal("stale", (await TickAt(w, "2026-10-07 13:59")).State);
    }

    [Fact]
    public async Task A_check_confirms_only_the_schedule_the_dataset_holds_and_never_from_the_future()
    {
        using var w = Watcher();
        await TickAt(w, "2026-10-07 12:00");
        // an older answer (a lagging mirror) does not replace the held schedule, so its check says nothing about it
        _source.Datasets.Enqueue(Checked(FakeSource.Data(Updated("2026-10-07 09:00", "2026-10-07 09:05", "dataset", Day("2026-10-07", ("A", "1:0")))), "2026-10-07 13:55"));
        var v = await TickAt(w, "2026-10-07 14:00");
        Assert.Equal(("stale", At("2026-10-07 11:45")), (v.State, v.CheckedAt!.Value));
        _source.Dataset = () => Checked(FakeSource.NotModified(), "2026-10-09 00:00");
        Assert.Equal(At("2026-10-07 11:45"), (await TickAt(w, "2026-10-07 14:30")).CheckedAt!.Value);
    }

    /// <summary>The dataset's older version, as a lagging mirror answers it; the same validator gets a 304 for it.</summary>
    private DtekDatasetResult Older() => _source.Asked[^1].Contains("old", StringComparison.Ordinal)
        ? FakeSource.NotModified("\"old\"")
        : FakeSource.Data(Updated("2026-10-07 09:00", "2026-10-07 09:05", "dataset", Day("2026-10-07", ("A", "1:0"))), "\"old\"");

    [Fact]
    public async Task Not_modified_after_an_answer_that_was_not_taken_in_confirms_nothing()
    {
        using var w = Watcher();
        await TickAt(w, "2026-10-07 12:00");
        _source.Dataset = () => Checked(Older(), "2026-10-07 13:55");
        await TickAt(w, "2026-10-07 14:00");
        _source.Dataset = () => Checked(Older(), "2026-10-07 15:25");
        var v = await TickAt(w, "2026-10-07 15:30");
        Assert.Equal(("stale", At("2026-10-07 11:45")), (v.State, v.CheckedAt!.Value));
    }

    [Fact]
    public async Task The_datasets_check_confirms_the_same_schedule_the_site_gave_and_not_another()
    {
        var station = new StationConfig { DataDir = _dir, DtekWatcher = Config(queues: House) };
        using var w = new DtekWatcherService(station, () => _source, new DtekStore(_store), _clock, _ => { });
        _source.Sites.Enqueue(FakeSource.Answer());   // the site answers once with the dataset's schedule, then is blocked
        await TickAt(w, "2026-10-07 12:00");
        _source.Dataset = () => Checked(FakeSource.NotModified(), "2026-10-07 15:25");
        var v = await TickAt(w, "2026-10-07 15:30");
        Assert.Equal(("ok", At("2026-10-07 15:25")), (v.State, v.CheckedAt!.Value));
        // the site then gives another schedule: the dataset is asked for whole again, and its check is not that one's
        _source.Sites.Enqueue(FakeSource.Answer(Updated("2026-10-07 16:20", "2026-10-07 16:25", "site", Day("2026-10-07", ("A", "20-21:0"), ("B", ""), ("C", "")))));
        await TickAt(w, "2026-10-07 16:40");
        _source.Asked.Clear();
        _source.Dataset = () => Checked(FakeSource.Data(TwoDays()), "2026-10-07 18:55");
        v = await TickAt(w, "2026-10-07 19:00");
        Assert.Equal(("stale", At("2026-10-07 16:40")), (v.State, v.CheckedAt!.Value));
        Assert.Equal("dataset", _source.Asked[0]);
    }

    [Theory]
    [InlineData("kyiv-region", "2026-10-07 13:25", "")]
    [InlineData("kyiv", "2026-10-07 13:20", "")]
    [InlineData("lviv", "2026-10-07 13:21", "")]
    [InlineData("odesa", null, "")]   // it changed then: that confirms the new schedule, never the one a lagging cache still answers
    [InlineData("sumy", null, "the collector's last check of sumy failed")]
    [InlineData("poltava", null, "the status row of poltava has no time")]
    [InlineData("volyn", null, "the status has no row of volyn")]
    public void The_collectors_status_names_each_regions_last_unchanged_check(string region, string? minute, string problem)
    {
        var (at, why) = DtekParser.ParseCheckedAt(Status.ReplaceLineEndings("\r\n"), region);
        Assert.Equal((minute is null ? null : At(minute), problem), (at?.AddSeconds(-at.Value.Second), why));
    }

    [Fact]
    public async Task A_check_that_cannot_be_read_is_logged_once_per_reason_and_when_it_is_back()
    {
        var log = new List<string>();
        var c = Config(queues: House);
        c.Site = false;
        using var w = new DtekWatcherService(new StationConfig { DataDir = _dir, DtekWatcher = c }, () => _source, new DtekStore(_store), _clock, log.Add);
        _source.Dataset = () => FakeSource.NotModified() with { CheckProblem = "HTTP 404" };
        await TickAt(w, "2026-10-07 12:00");
        await TickAt(w, "2026-10-07 12:30");
        _source.Dataset = () => FakeSource.NoData();   // no dataset answer says nothing about the check
        await TickAt(w, "2026-10-07 13:00");
        _source.Dataset = () => Checked(FakeSource.NotModified(), "2026-10-07 13:25");
        await TickAt(w, "2026-10-07 13:30");
        await TickAt(w, "2026-10-07 14:00");
        Assert.Equal(["dtek watcher: the dataset's last check is not known: HTTP 404", "dtek watcher: the dataset's last check is known again"], log.Where(l => l.Contains("last check", StringComparison.Ordinal)));
    }

    private sealed class Stub(Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Seen { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add(request.RequestUri!.ToString());
            return Task.FromResult(answer(request.RequestUri!));
        }
    }

    private static HttpResponseMessage Text(string body, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };

    private static bool IsStatus(Uri u) => u.AbsolutePath.EndsWith("/STATUS.md", StringComparison.Ordinal);

    private static async Task<(DtekDatasetResult Result, List<string> Seen)> Read(string url, Func<Uri, HttpResponseMessage> answer)
    {
        using var stub = new Stub(answer);
        var config = Config();
        config.DatasetUrl = url;
        using var source = new DtekHttpSource(config, stub);
        return (await source.DatasetAsync("\"v\"", CancellationToken.None), stub.Seen);
    }

    private const string Raw = "https://raw.githubusercontent.com/owner/repo/main/";

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NotModified)]
    public async Task The_check_is_read_beside_the_dataset_changed_or_not(HttpStatusCode code)
    {
        var (r, seen) = await Read(Raw + "data/kyiv-region.json", u => IsStatus(u) ? Text(Status) : Text(code == HttpStatusCode.OK ? Fixture("dataset.json") : "", code));
        Assert.Equal((DtekStatus.Ok, (DateTimeOffset?)At("2026-10-07 13:25").AddSeconds(3)), (r.Status, r.CheckedAt));
        Assert.Equal([Raw + "data/kyiv-region.json", Raw + "STATUS.md"], seen);
    }

    [Theory]
    [InlineData("missing", "HTTP 404")]
    [InlineData("no route", "no route")]
    [InlineData("redirect", "HTTP 302")]
    [InlineData("too big", "the dataset's status is over 4 MB")]
    public async Task A_check_that_fails_never_fails_the_dataset_nor_leaves_its_host(string how, string problem)
    {
        HttpResponseMessage Bad()
        {
            switch (how)
            {
                case "no route": throw new HttpRequestException(how);
                case "missing": return Text("404", HttpStatusCode.NotFound);
                case "too big": return Text(new string('x', DtekHttpSource.MaxBody + 1));
                default:
                    var moved = Text("", HttpStatusCode.Found);
                    moved.Headers.Location = new Uri("https://elsewhere.example/x");
                    return moved;
            }
        }
        var (r, seen) = await Read(Raw + "data/kyiv-region.json", u => IsStatus(u) ? Bad() : Text(Fixture("dataset.json")));
        Assert.Equal((DtekStatus.Ok, (DateTimeOffset?)null, problem), (r.Status, r.CheckedAt, r.CheckProblem));
        Assert.Equal([Raw + "data/kyiv-region.json", Raw + "STATUS.md"], seen);
    }

    [Theory]
    [InlineData("https://data.example/main/data/kyiv-region.json", HttpStatusCode.OK)]   // another host: its lastUpdated is all there is
    [InlineData(Raw + "kyiv-region.json", HttpStatusCode.OK)]                            // not the dataset's layout
    [InlineData(Raw + "data/kyiv-region.json", HttpStatusCode.NotFound)]                 // no dataset, nothing to confirm
    public async Task No_check_is_asked_for_where_there_is_none(string address, HttpStatusCode code)
    {
        var (r, seen) = await Read(address, _ => Text(Fixture("dataset.json"), code));
        Assert.Null(r.CheckedAt);
        Assert.Equal([address], seen);
    }
}
