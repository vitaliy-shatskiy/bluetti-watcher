using BluettiWatcher.Decision;
using BluettiWatcher.Http;
using BluettiWatcher.Io;
using BluettiWatcher.Runtime;
using static BluettiWatcher.Tests.Fx;

namespace BluettiWatcher.Tests;

/// <summary>What an upgrade, a capacity save and a station change keep and clear (design.md §4 Station identity, §7 Battery time).</summary>
public sealed class CapacityChangeTests
{
    private const string Route = "/api/settings/capacity";

    /// <summary>A reader that runs <paramref name="during"/> while the poll waits for its answer.</summary>
    private sealed class SlowReader(Func<Task> during) : IStationReader
    {
        public async Task<Reading?> ReadAsync(CancellationToken ct)
        {
            await during();
            return Bat(4);
        }
    }

    // Data without a stamp was learned with config.json's capacityWh, or with 2304 when it had none.
    [Theory]
    [InlineData("AC200PL", null, 2304)]
    [InlineData("AC200PL", 2304, 2304)]
    [InlineData("EL100V2", 1024, 1024)]
    [InlineData("AC500", 6144, 6144)]
    public async Task Upgrade_keeps_the_efficiency_and_model_learned_with_the_capacity_still_in_force(string type, int? configured, int capacity)
    {
        long at = T0.ToUnixTimeSeconds();
        string learned = $"0.7;{at}", model = new FittedRuntime(new LossFit(2, 115.0 / capacity, 10), null, null, at).Format();
        using var w = new SourcesWorld(
            seed: store =>
            {
                store.SetMeta(StationApi.LearnedKey, learned);
                store.SetMeta(StationApi.ModelKey, model);
            },
            config: c =>
            {
                c.Type = type;
                if (configured is { } wh) c.CapacityWh = wh;
            });

        var (_, now) = await w.SendAsync(SourcesWorld.Req("GET", "/api/now"));

        Assert.Equal(capacity, now.GetProperty("capacityWh").GetInt32());
        Assert.Equal("0.7", now.GetProperty("learnedEfficiency").ToString());
        Assert.Equal(learned, w.Store.GetMeta(StationApi.LearnedKey));
        Assert.Equal(model, w.Store.GetMeta(StationApi.ModelKey));
        Assert.Equal(StationApi.FormatCapacity(capacity), w.Store.GetMeta(StationApi.RuntimeCapacityKey));
    }

    [Theory]
    [InlineData("""{"capacityWh":null}""")]
    [InlineData("""{"capacityWh":1500}""")]
    public async Task A_capacity_saved_during_a_poll_keeps_its_reading(string body)
    {
        using var w = new SourcesWorld();
        int status = 0;
        var reader = new SlowReader(async () => status = (await w.SendAsync(SourcesWorld.Req("PUT", Route, body))).Status);
        using var service = new StationService(w.Config, reader, w.Actions, w.Hibernator, new FixedFlag(FlagView.Normal), w.Store, w.Clock, w.Log);

        await service.PollAsync(TestContext.Current.CancellationToken);

        Assert.Equal(200, status);
        Assert.Equal(4, service.LastAccepted?.Soc);
    }

    [Fact]
    public async Task A_capacity_saved_while_the_store_fails_answers_200()
    {
        using var w = new SourcesWorld();
        w.Store.Dispose();

        var (status, body) = await w.SendAsync(SourcesWorld.Req("PUT", Route, """{"capacityWh":1500}"""));

        Assert.Equal(200, status);
        Assert.Equal(1500, body.GetProperty("effectiveCapacityWh").GetInt32());
        Assert.Equal(1500, CapacityFile.Read(w.Dir, w.Log));
    }

    private static readonly StationIdentity OldStation = new("11:22:33:44:55:66", "EL100V2");

    /// <summary>A station picked on the page with its own capacity; config.json names another one.</summary>
    private static SourcesWorld WithPageStation()
    {
        var w = new SourcesWorld(config: c => (c.PageStation, c.PageCapacityWh) = (OldStation, 4096));
        CapacityFile.Write(w.Dir, 4096);
        return w;
    }

    [Fact]
    public async Task A_station_change_is_refused_whole_when_capacity_json_cannot_be_deleted()
    {
        using var w = WithPageStation();
        StationFile.Write(w.Dir, OldStation);
        int status;
        using (File.OpenRead(CapacityFile.PathOf(w.Dir))) (status, _) = await w.SendAsync(SourcesWorld.Req("DELETE", "/api/setup/station"));

        Assert.Equal(500, status);
        Assert.Equal(OldStation, w.Config.Station);
        Assert.True(File.Exists(StationFile.PathOf(w.Dir)));
        Assert.Equal((4096, 4096), (w.Config.PageCapacityWh, CapacityFile.Read(w.Dir, w.Log)));
    }

    [Fact]
    public async Task A_refused_station_change_keeps_the_capacity()
    {
        using var w = WithPageStation();
        Directory.CreateDirectory(StationFile.PathOf(w.Dir));   // a directory there: the file can be neither written nor deleted

        var (status, _) = await w.SendAsync(SourcesWorld.Req("DELETE", "/api/setup/station"));

        Assert.Equal(500, status);
        Assert.Equal(OldStation, w.Config.Station);
        Assert.Equal((4096, 4096), (w.Config.PageCapacityWh, CapacityFile.Read(w.Dir, w.Log)));
    }

    [Fact]
    public async Task The_old_capacity_goes_with_the_station_when_the_store_fails()
    {
        using var w = WithPageStation();
        w.Store.Dispose();

        await Record.ExceptionAsync(() => w.SendAsync(SourcesWorld.Req("DELETE", "/api/setup/station")));

        Assert.NotEqual(OldStation, w.Config.Station);
        Assert.Equal((null, null), (w.Config.PageCapacityWh, CapacityFile.Read(w.Dir, w.Log)));
    }
}
