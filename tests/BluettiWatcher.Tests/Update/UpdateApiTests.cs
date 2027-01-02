using System.Text;
using BluettiWatcher.Http;
using BluettiWatcher.Update;
using static BluettiWatcher.Tests.Update.Ux;

namespace BluettiWatcher.Tests.Update;

public sealed class UpdateApiTests : IDisposable
{
    private const int Port = 18940;
    private readonly UpdateDesk _desk = new();

    public void Dispose() => _desk.Dispose();

    private static HttpRequest Req(string method, string path, string body = "", params (string, string)[] headers)
    {
        var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Host"] = $"127.0.0.1:{Port}" };
        foreach (var (k, v) in headers) h[k] = v;
        return new HttpRequest(method, path, new Dictionary<string, string>(), h, Encoding.UTF8.GetBytes(body));
    }

    private static (int Status, string Body) Ask(UpdateService updates, string method, string path, string body = "")
    {
        var r = UpdateApi.Handle(Req(method, path, body, ("X-Station", "1")), updates, Port)!;
        return (r.Status, Encoding.UTF8.GetString(r.Body));
    }

    [Theory]
    [InlineData("PUT", "/api/update", """{ "auto": true }""")]
    [InlineData("POST", "/api/update/install", "")]
    [InlineData("POST", "/api/update/broker", "")]
    public async Task Write_WithoutTheGuard_Is403(string method, string path, string body)
    {
        _desk.Broker = new Version(2, 1, 9);
        var updates = await _desk.Offering();
        string before = Ask(updates, "GET", "/api/update").Body;
        Assert.Equal(403, UpdateApi.Handle(Req(method, path, body), updates, Port)!.Status);
        Assert.Equal(403, UpdateApi.Handle(Req(method, path, body, ("X-Station", "1"), ("Origin", "https://evil.example")), updates, Port)!.Status);
        Assert.Equal(before, Ask(updates, "GET", "/api/update").Body);
    }

    [Fact]
    public async Task Get_AnswersTheWholeState()
    {
        _desk.Broker = new Version(2, 1, 0);
        var updates = await _desk.Offering();
        _desk.Reading = Fx.Bat(50);
        const string expected = """
            {"current":"2.2.0","latest":"2.2.1","state":"available","auto":false,"checkedAt":"2026-12-30T12:10:00+00:00",
            "notesUrl":"https://github.com/vitaliy-shatskiy/bluetti-watcher/releases/tag/v2.2.1","canInstall":false,
            "problem":{"code":"needs-mains","text":"an update needs the mains","args":[]},
            "broker":{"state":"manual","version":"2.1.0","problem":{"code":"broker-manual","text":"this broker has no update command: run install.ps1 -Broker -Apply in an elevated shell","args":[]}}}
            """;
        Assert.Equal((200, string.Concat(expected.Split('\n').Select(l => l.TrimEnd('\r')))), Ask(updates, "GET", "/api/update"));
        Assert.Equal("""{"current":"2.2.0","latest":null,"state":"current","auto":false,"checkedAt":null,"notesUrl":null,"canInstall":false,"problem":null,"broker":{"state":"none","version":null,"problem":null}}""",
            Encoding.UTF8.GetString(UpdateApi.ToJson(new UpdateService.View("2.2.0", null, "current", false, null, null, false, null, new BrokerRefresh.View("none", null, null)))));
    }

    [Fact]
    public async Task Writes_AnswerTheStateAtOnceOrTheRefusal()
    {
        var updates = await _desk.Offering();
        var (status, body) = Ask(updates, "PUT", "/api/update", """{ "auto": true }""");
        Assert.Equal(200, status);
        Assert.Contains("\"auto\":true", body, StringComparison.Ordinal);
        Assert.True(_desk.State.Auto);
        (status, body) = Ask(updates, "POST", "/api/update/install");
        Assert.Equal(202, status);
        Assert.Contains("\"state\":\"downloading\"", body, StringComparison.Ordinal);
        Assert.Equal((409, """{"code":"busy","message":"an update is already under way"}"""), Ask(updates, "POST", "/api/update/install"));
    }

    [Fact]
    public void Put_WhenUpdatesOff_Is409Off()
    {
        _desk.Config.UpdateCheck = false;
        _desk.Save(Offered());
        var updates = _desk.Start();
        var (status, body) = Ask(updates, "PUT", "/api/update", """{ "auto": false }""");
        Assert.Equal(409, status);
        Assert.Contains("""{"code":"off",""", body, StringComparison.Ordinal);
        Assert.True(_desk.State.Auto);
    }

    [Theory]
    [InlineData("PUT", "/api/update", """{ "auto": 1 }""", 400)]
    [InlineData("PUT", "/api/update", "[true]", 400)]
    [InlineData("PUT", "/api/update", "{ half", 400)]
    [InlineData("DELETE", "/api/update", "", 405)]
    [InlineData("GET", "/api/update/install", "", 405)]
    public void Handle_BadBodyOrMethod_IsRefused(string method, string path, string body, int status) =>
        Assert.Equal(status, Ask(_desk.Start(), method, path, body).Status);

    // The wiring: the service's own router hands the route over.
    [Fact]
    public async Task StationApi_ServesTheRouteOnlyWithTheUpdates()
    {
        using (var db = new BluettiWatcher.Storage.StationStore(Path.Combine(_desk.Config.DataDir, "station.db")))
        using (var service = new StationService(_desk.Config, new QueueReader(), new FakeActions(), new FakeHibernator(true), new FixedFlag(Fx.Flag()), db, _desk.Clock, _ => { }))
        {
            var with = new StationApi(_desk.Config, service, db, _desk.Clock, Noon, updates: _desk.Start());
            var without = new StationApi(_desk.Config, service, db, _desk.Clock, Noon);
            Assert.Equal(200, (await with.HandleAsync(Req("GET", "/api/update"), CancellationToken.None)).Status);
            Assert.Equal(404, (await without.HandleAsync(Req("GET", "/api/update"), CancellationToken.None)).Status);
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }
}
