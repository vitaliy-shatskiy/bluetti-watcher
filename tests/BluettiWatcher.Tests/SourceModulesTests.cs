using BluettiWatcher.Decision;
using BluettiWatcher.Io;
using static BluettiWatcher.Tests.Fx;

namespace BluettiWatcher.Tests;

/// <summary>design.md §4 Reading sources: the sources are modules of one list; the fallback over them reads as before.</summary>
public sealed class SourceModulesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bluetti-modules-test-" + Guid.NewGuid().ToString("N"));

    public SourceModulesTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>An implausible SOC is rejected (the decision's check stands in): the fallback then asks the next source.</summary>
    private static string Check(Reading r) => r.Soc > 100 ? "implausible" : "";

    [Theory]
    // The answers of the 1.10.6 fallback (Bluetooth with the cloud behind it), case by case.
    [InlineData(60.0, 70.0, "bluetooth", 60.0, 0)]    // Bluetooth answers: the cloud is never called
    [InlineData(null, 70.0, "cloud", 70.0, 1)]        // Bluetooth silent: the cloud answers
    [InlineData(null, null, null, null, 1)]           // neither answers
    [InlineData(150.0, 70.0, "cloud", 70.0, 1)]       // Bluetooth rejected: the cloud's reading is used
    [InlineData(150.0, null, "bluetooth", 150.0, 1)]  // Bluetooth rejected, the cloud silent: Bluetooth's goes on
    [InlineData(150.0, 160.0, "bluetooth", 150.0, 1)] // both rejected: Bluetooth's goes on
    public async Task Sources_come_from_one_list_and_the_fallback_reads_as_before(double? btSoc, double? cloudSoc, string? source, double? soc, int cloudReads)
    {
        var cfg = new StationConfig { DataDir = _dir, Mac = "AA:BB:CC:DD:EE:FF" };
        await File.WriteAllTextAsync(cfg.CloudTokenFile, "{}", TestContext.Current.CancellationToken);   // signed in: the auto source calls the cloud
        static QueueReader Reader(double? answer) => new() { Default = answer is { } s ? Bat(s) : null };
        var (bt, cloud) = (Reader(btSoc), Reader(cloudSoc));

        var list = SourceModule.List(cfg, bt, cloud, static () => new CloudStatus("ok", "signed in", null));
        Assert.Equal([(SourceModule.BluetoothId, 1), (SourceModule.CloudId, 2)], list.Select(m => (m.Id, m.Order)).ToArray());
        Assert.All(list, m => Assert.True(m.Enabled()));
        Assert.All(list, m => Assert.Null(m.Problem()));

        var r = await new FallbackReader(list, Check).ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal((source, soc), (r?.Source, r?.Soc));
        Assert.Equal((1, cloudReads), (bt.Reads, cloud.Reads));
    }

    [Theory]
    [InlineData(false, "no-station")]   // nothing chosen anywhere
    [InlineData(true, "no-address")]    // a station picked from the cloud account: chosen, with no Bluetooth address
    public void Problem_BluetoothWithoutAnAddress_SaysWhetherAStationIsChosen(bool picked, string code)
    {
        var cfg = new StationConfig { DataDir = _dir };
        if (picked) cfg.PageStation = new StationIdentity("", "AC200PL");

        var bt = SourceModule.List(cfg, new QueueReader(), new QueueReader(), static () => new CloudStatus("ok", "signed in", null))
            .Single(m => string.Equals(m.Id, SourceModule.BluetoothId, StringComparison.Ordinal));

        Assert.Equal(code, bt.Problem()?.Code);
    }
}
