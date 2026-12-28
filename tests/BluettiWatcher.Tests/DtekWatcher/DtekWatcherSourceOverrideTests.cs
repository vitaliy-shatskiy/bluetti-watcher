using BluettiWatcher.DtekWatcher;
using BluettiWatcher.Storage;
using static BluettiWatcher.Tests.DtekWatcher.Dx;

namespace BluettiWatcher.Tests.DtekWatcher;

/// <summary>The schedule source set from the page (design.md §11 rules 8, 30, 31).</summary>
public sealed class DtekWatcherSourceOverrideTests : IDisposable
{
    private const string PageUrl = "https://be-svitlo.example.org/schedule-by-queue?queue=4.1";
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bluetti-watcher-test-" + Guid.NewGuid().ToString("N"));
    private readonly StationStore _store;
    private readonly ManualClock _clock = new(At("2026-10-07 12:00"));
    private readonly FakeSource _source = new();
    /// <summary>The dataset URL each source was built for.</summary>
    private readonly List<string> _built = [];

    public DtekWatcherSourceOverrideTests()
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

    private StationConfig Station(bool enabled = true)
    {
        var c = Config(queues: House);
        c.Site = false;
        c.Enabled = enabled;
        return new StationConfig { DataDir = _dir, DtekWatcher = c };
    }

    private (DtekWatcherService Watcher, DtekSourceSettings Settings) Watcher(StationConfig config)
    {
        var settings = new DtekSourceSettings(config, _ => { });
        return (new DtekWatcherService(config, () => { _built.Add(settings.EffectiveUrl); return _source; }, new DtekStore(_store), _clock, _ => { }, settings), settings);
    }

    private async Task<bool> TickAt(DtekWatcherService w, string wall)
    {
        _clock.Now = At(wall);
        return await w.TickAsync(CancellationToken.None);
    }

    private string History() => _store.GetMeta("dtekWatcherHistory") ?? "";

    // design.md §11 DTEK module, rules 8, 30
    [Fact]
    public async Task A_saved_url_turns_a_disabled_module_on_reads_at_once_and_drops_a_stale_answer()
    {
        // on from config: the config URL's schedule, history and validator are held
        var (w, settings) = Watcher(Station());
        using (w)
        {
            _source.Datasets.Enqueue(FakeSource.Data(TwoDays()) with { CheckedAt = At("2026-10-07 12:05") });
            Assert.True(await TickAt(w, "2026-10-07 12:00"));
            Assert.Equal(At("2026-10-07 12:05"), w.View(false, null).CheckedAt);
            Assert.Equal("\"v1\"", w.DatasetETag);
            Assert.Contains("start", History(), StringComparison.Ordinal);
            // a read in flight while the URL is saved: its answer is dropped and records no attempt
            _source.Dataset = () =>
            {
                Assert.Null(settings.Set(PageUrl));
                Assert.Equal("none", w.View(false, null).State);   // the page looks before the old read answers: the state is already the new source's
                return FakeSource.Data(Updated("2026-10-07 12:20", "2026-10-07 12:25", "dataset", Day("2026-10-07", ("A", "1:0"))), "\"stale\"");
            };
            Assert.True(await TickAt(w, "2026-10-07 12:31"));
            var v = w.View(false, null);
            Assert.Equal(("none", "", "off"), (v.State, v.Update, v.DatasetState));   // the old schedule dropped, no attempt of the new source yet
            Assert.Null(w.DatasetETag);
            Assert.Equal("[]", History());
            Assert.Equal(House, v.Queues);   // queues, group, site and address are not the URL's
            // the next pass reads the new URL at once, from a source built for its host, without the old validator
            _source.Dataset = () => FakeSource.Data(TwoDays(), "\"p1\"");
            Assert.True(await TickAt(w, "2026-10-07 12:32"));
            Assert.Equal([Station().DtekWatcher.DatasetUrl, PageUrl], _built);
            Assert.Equal(["dataset", "dataset \"v1\"", "dataset"], _source.Asked);
            Assert.Equal(("ok", "\"p1\""), (w.View(false, null).State, w.DatasetETag));
            Assert.Equal(At("2026-10-07 11:45"), w.View(false, null).CheckedAt);   // the old source's check is not the new one's
        }

        // off in config.json: a URL saved through the guard turns it on; the waiting loop is woken and reads at once
        _source.Asked.Clear();
        File.Delete(DtekSourceFile.PathOf(_dir));
        _store.SetMeta("dtekWatcher", "{}");   // a module that never ran
        var off = Station(enabled: false);
        var offSettings = new DtekSourceSettings(off, _ => { });
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _source.Dataset = () => { asked.TrySetResult(); return FakeSource.Data(TwoDays()); };
        using var guard = new DtekWatcherGuard(off, new DtekStore(_store), _clock, _ => { },
            () => new DtekWatcherService(off, () => { _built.Add(offSettings.EffectiveUrl); return _source; }, new DtekStore(_store), _clock, _ => { }, offSettings), offSettings);
        using var stop = new CancellationTokenSource();
        var loop = guard.RunAsync(stop.Token);
        Assert.Equal("off", guard.View(false, null).State);
        Assert.Empty(_source.Asked);
        Assert.Null(guard.SetSource(PageUrl));
        await asked.Task.WaitAsync(Bound, TestContext.Current.CancellationToken);
        Assert.Equal(PageUrl, _built[^1]);
        Assert.True(guard.SourceView().Enabled);
        await stop.CancelAsync();
        await loop.WaitAsync(Bound, TestContext.Current.CancellationToken);
    }

    // design.md §11 DTEK module, rules 8, 30
    [Fact]
    public async Task An_empty_url_returns_to_config_and_an_override_survives_a_restart()
    {
        var config = Station(enabled: false);
        var (w, settings) = Watcher(config);
        using (w)
        {
            Assert.Null(settings.Set("  " + PageUrl + " "));
            Assert.Equal((PageUrl, PageUrl, true), (settings.Url, settings.EffectiveUrl, w.Enabled));
            Assert.True(File.Exists(DtekSourceFile.PathOf(_dir)));
        }
        // a restart: the saved URL still applies
        var (again, restarted) = Watcher(config);
        using (again)
        {
            Assert.Equal((PageUrl, true), (restarted.Url, again.Enabled));
            Assert.True(await TickAt(again, "2026-10-07 12:00"));
            Assert.Equal(PageUrl, _built[^1]);
            // empty: the file goes, config.json's URL and enabled apply again
            Assert.Null(restarted.Set(""));
            Assert.False(File.Exists(DtekSourceFile.PathOf(_dir)));
            Assert.Equal(((string?)null, config.DtekWatcher.DatasetUrl, false), (restarted.Url, restarted.EffectiveUrl, again.Enabled));
            Assert.False(await TickAt(again, "2026-10-07 13:00"));
            Assert.Equal("off", again.View(false, null).State);
        }
        // empty never turns a config-enabled module off
        var (on, onSettings) = Watcher(Station());
        using (on)
        {
            Assert.Null(onSettings.Set(""));
            Assert.True(on.Enabled);
            Assert.True(await TickAt(on, "2026-10-07 14:00"));
        }
        // an override that is no valid URL is ignored: config applies
        await File.WriteAllTextAsync(DtekSourceFile.PathOf(_dir), """{"url":"http://plain.example/x"}""", TestContext.Current.CancellationToken);
        Assert.Null(new DtekSourceSettings(Station(), _ => { }).Url);
    }

    // design.md §11 DTEK module, rule 31
    [Fact]
    public async Task Forced_reads_are_at_least_30_seconds_apart()
    {
        var (w, _) = Watcher(Station());
        using (w)
        {
            Assert.True(await TickAt(w, "2026-10-07 12:00"));
            // asked 10 s after a read: not yet; at 30 s: one read for any number of asks
            w.Refresh();
            _clock.Now = At("2026-10-07 12:00").AddSeconds(10);
            Assert.False(await w.TickAsync(CancellationToken.None));
            for (int k = 0; k < 5; k++) w.Refresh();
            _clock.Now = At("2026-10-07 12:00").AddSeconds(29);
            Assert.False(await w.TickAsync(CancellationToken.None));
            _clock.Now = At("2026-10-07 12:00").AddSeconds(30);
            Assert.True(await w.TickAsync(CancellationToken.None));
            _clock.Now = At("2026-10-07 12:00").AddSeconds(45);
            Assert.False(await w.TickAsync(CancellationToken.None));   // the asks were one
            Assert.Equal(At("2026-10-07 12:00").AddSeconds(30), w.SourceView().TriedAt);
            // another ask 15 s after the forced read waits for its 30 s too
            w.Refresh();
            _clock.Now = At("2026-10-07 12:00").AddSeconds(50);
            Assert.False(await w.TickAsync(CancellationToken.None));
            _clock.Now = At("2026-10-07 12:01");
            Assert.True(await w.TickAsync(CancellationToken.None));
            Assert.Equal(3, _source.Asked.Count);
            // no ask: the 30-minute cadence
            _clock.Now = At("2026-10-07 12:20");
            Assert.False(await w.TickAsync(CancellationToken.None));
        }
    }

    // design.md §11 DTEK module, rule 30
    [Fact]
    public async Task A_schedule_saved_from_another_url_is_dropped_at_start()
    {
        var (w, _) = Watcher(Station());
        using (w) Assert.True(await TickAt(w, "2026-10-07 12:00"));
        // the same source after a restart: everything is kept
        var (same, _) = Watcher(Station());
        using (same) Assert.Equal(("ok", "\"v1\""), (same.View(false, null).State, same.DatasetETag));
        // a crash between the override's write and the reset: the next start drops the schedule, history and validator before the first read
        DtekSourceFile.Write(_dir, PageUrl);
        _source.Asked.Clear();
        var (moved, _) = Watcher(Station());
        using (moved)
        {
            Assert.Equal("none", moved.View(false, null).State);
            Assert.Null(moved.DatasetETag);
            Assert.Equal("[]", History());
            Assert.True(await TickAt(moved, "2026-10-07 12:05"));
            Assert.Equal(["dataset"], _source.Asked);   // asked whole: no old validator, no 30-minute wait
        }
        // config.json's URL edited between runs (no override): the same
        File.Delete(DtekSourceFile.PathOf(_dir));
        var edited = Station();
        edited.DtekWatcher.DatasetUrl = "https://other.example.org/region.json";
        var (other, _) = Watcher(edited);
        using (other) Assert.Equal("none", other.View(false, null).State);
    }
}
