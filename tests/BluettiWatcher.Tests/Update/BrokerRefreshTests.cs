using System.ComponentModel;
using System.Net;
using BluettiWatcher.Update;
using static BluettiWatcher.Tests.Update.Ux;

namespace BluettiWatcher.Tests.Update;

/// <summary>The service runs 2.2.1; its admin broker is as old as the test says.</summary>
public sealed class BrokerRefreshTests : IDisposable
{
    private readonly UpdateDesk _desk = new() { Broker = V220 };

    public void Dispose() => _desk.Dispose();

    private static (string State, string? Problem) Seen(UpdateService s) => (s.Now().Broker.State, s.Now().Broker.Problem?.Code);

    [Theory]
    [InlineData(null, "none", null, "broker-refused")]
    [InlineData("2.1.0", "manual", "broker-manual", "broker-manual")]
    [InlineData("2.1.9.7", "manual", "broker-manual", "broker-manual")]
    [InlineData("2.2.0", "offered", null, null)]
    [InlineData("2.2.1", "current", null, "broker-refused")]
    [InlineData("2.3.0", "current", null, "broker-refused")]
    public void Offered_OnlyForAnOlderBrokerThatKnowsTheCommand(string? installed, string state, string? problem, string? refused)
    {
        _desk.Broker = installed is null ? null : new Version(installed);
        var service = _desk.Start("2.2.1");
        Assert.Equal((state, problem), Seen(service));
        Assert.Equal(refused, service.PressBroker()?.Code);
    }

    [Fact]
    public async Task Pressed_ZipIsFetchedFirst_ThenThePromptIsWaitedFor()
    {
        var service = _desk.Start("2.2.1");
        var prompt = new TaskCompletionSource<int>();
        string? started = null;
        _desk.Elevate = exe =>
        {
            Assert.True(File.Exists(_desk.InUpdate("2.2.1", "bw.zip")));
            Assert.True(File.Exists(_desk.InUpdate("2.2.1", "update.json")));
            started = exe;
            return prompt.Task;
        };
        Assert.Null(service.PressBroker());
        Assert.Equal(("waiting", null), Seen(service));
        Assert.Equal("busy", service.PressBroker()?.Code);
        var pass = service.PassAsync(CancellationToken.None);
        Assert.Equal(("waiting", null), Seen(service));
        _desk.Broker = V221;
        prompt.SetResult(0);
        await pass;
        Assert.Equal(("current", null), Seen(service));
        Assert.EndsWith(@"\BluettiWatcher\broker\bin\BluettiWatcher.exe", started, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pressed_ZipIsThere_AsksGitHubNothing()
    {
        Directory.CreateDirectory(_desk.InUpdate("2.2.1"));
        UpdateDesk.Put(_desk.InUpdate("2.2.1", "update.json"), "{}");
        UpdateDesk.Put(_desk.InUpdate("2.2.1", "bw.zip"), "");
        Directory.CreateDirectory(_desk.InUpdate("2.3.0"));   // of an update that failed: the command would take the highest
        _desk.Elevate = _ =>
        {
            Assert.Equal([_desk.InUpdate("2.2.1")], Directory.GetDirectories(_desk.InUpdate()));
            return Task.FromResult(0);
        };
        var service = _desk.Start("2.2.1");
        Assert.Null(service.PressBroker());
        await service.PassAsync(CancellationToken.None);
        Assert.Equal(0, _desk.Requests);
        Assert.Null(Seen(service).Problem);
    }

    [Fact]
    public async Task PromptDeclined_IsSaidAndRests()
    {
        int prompts = 0;
        _desk.Elevate = _ =>
        {
            prompts++;
            throw new Win32Exception(1223);
        };
        var service = _desk.Start("2.2.1");
        Assert.Null(service.PressBroker());
        await service.PassAsync(CancellationToken.None);
        Assert.Equal(("offered", "broker-declined"), Seen(service));
        _desk.Clock.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal("broker-declined", service.PressBroker()?.Code);
        _desk.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(service.PressBroker());
        await service.PassAsync(CancellationToken.None);
        Assert.Equal(2, prompts);
    }

    [Theory]
    [InlineData(1, "broker-refused")]
    [InlineData(2, "broker-failed")]
    [InlineData(null, "broker-failed")]   // it did not start
    public async Task Pressed_CommandFails_SaysWhy(int? exit, string problem)
    {
        _desk.Elevate = _ => exit is { } code ? Task.FromResult(code) : throw new Win32Exception(2);
        var service = _desk.Start("2.2.1");
        Assert.Null(service.PressBroker());
        await service.PassAsync(CancellationToken.None);
        Assert.Equal(("offered", problem), Seen(service));
    }

    [Theory]
    [InlineData("newer", "broker-failed")]   // only the latest release can be downloaded
    [InlineData("no answer", "download-failed")]
    [InlineData("other zip", "bad-file")]
    public async Task Pressed_ZipCannotBeHad_RaisesNoPrompt(string what, string problem)
    {
        if (what is "newer") _desk.Latest = () => Bytes(UpdateJson(TextFor(UpdateDesk.Release, "2.3.0")));
        if (what is "no answer") _desk.Latest = () => new HttpResponseMessage(HttpStatusCode.BadGateway);
        if (what is "other zip") _desk.ZipAnswer = () => Bytes([.. UpdateDesk.Release, 0]);
        var service = _desk.Start("2.2.1");   // a prompt throws in this desk
        Assert.Null(service.PressBroker());
        await service.PassAsync(CancellationToken.None);
        Assert.Equal(("offered", problem), Seen(service));
    }

    [Fact]
    public void Pressed_FromAnotherFolder_IsRefused()
    {
        _desk.ProcessFolder = _desk.Config.DataDir;
        Assert.Equal("other-folder", _desk.Start("2.2.1").PressBroker()?.Code);
    }
}
