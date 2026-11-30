using System.Text;
using System.Text.Json;
using BluettiWatcher.Decision;
using BluettiWatcher.Http;
using BluettiWatcher.Io;
using BluettiWatcher.Storage;
using static BluettiWatcher.Tests.Fx;

namespace BluettiWatcher.Tests;

/// <summary>
/// Program.cs's wiring over a first run (design.md §4 First-run setup): no mac, the real cloud reader on canned answers, the
/// setup API with the store and the cloud. Without <c>config</c> the config is read as a start reads it: station.json from
/// <c>dataDir</c>, so a second world over the same directory is a restart.
/// </summary>
internal sealed class FirstRunWorld : IDisposable
{
    public FirstRunWorld(string dataDir, CannedHandler cloud, ManualClock clock, Action<string> log, StationConfig? config = null)
    {
        Config = config ?? new StationConfig { DataDir = dataDir, PageStation = StationFile.Read(dataDir, log) };
        Store = new StationStore(Path.Combine(dataDir, "station.db"));
        Cloud = new BluettiCloudReader(Config, cloud, clock, log);
        Sources = SourceModule.List(Config, new QueueReader(), Cloud, Cloud.AccountStatus, () => Cloud.NoDevice);
        Service = new StationService(Config, new FallbackReader(Sources, log: log), new FakeActions(), new FakeHibernator(true), new FixedFlag(FlagView.Normal), Store, clock, log)
        {
            NeedsSetup = () => SourceModule.NeedsSetup(Sources),
        };
        Api = new StationApi(Config, Service, Store, clock, T0, setup: new SetupApi(Config, Service, Sources, log, store: Store, cloud: Cloud));
    }

    public StationConfig Config { get; }
    public StationStore Store { get; }
    public BluettiCloudReader Cloud { get; }
    public IReadOnlyList<SourceModule> Sources { get; }
    public StationService Service { get; }
    public StationApi Api { get; }

    public (string Code, string Text)? CloudProblem => Sources.Single(m => m.Id == SourceModule.CloudId).Problem();

    /// <summary>A token pair issued at <paramref name="createdAt"/>: signed in.</summary>
    public static void SignIn(StationConfig config, DateTimeOffset createdAt) =>
        File.WriteAllText(config.CloudTokenFile, $$"""{"access_token":"A-1","refresh_token":"R-1","token_type":"bearer","expires_in":2678400,"created_at":{{createdAt.ToUnixTimeSeconds()}}}""");

    /// <summary>getDeviceLastAlive's answer at the clock's time with the charge <paramref name="soc"/>.</summary>
    public static string LastAlive(ManualClock clock, string soc) =>
        $$$"""{"msgCode":0,"message":"OK","data":{"allFieldIsNull":false,"timestamp":"{{{TimeZoneInfo.ConvertTime(clock.GetUtcNow(), clock.Zone).ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)}}}","batterySoc":"{{{soc}}}","powerGridIn":"0","acSwitch":"1","powerAcOut":"169","powerPvIn":null,"powerDcOut":null}}""";

    /// <summary>A request through the API with the page's guard header.</summary>
    public async Task<(int Status, JsonElement Body)> SendAsync(string method, string path, string body = "")
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Host"] = "127.0.0.1:18940", ["X-Station"] = "1" };
        var resp = await Api.HandleAsync(new HttpRequest(method, path, new Dictionary<string, string>(), headers, Encoding.UTF8.GetBytes(body)), CancellationToken.None);
        string text = Encoding.UTF8.GetString(resp.Body);
        return (resp.Status, resp.ContentType.StartsWith("application/json", StringComparison.Ordinal) && text.Length > 0 ? JsonElement.Parse(text) : default);
    }

    public void Dispose()
    {
        Service.Dispose();
        Cloud.Dispose();
        Store.Dispose();
    }
}
