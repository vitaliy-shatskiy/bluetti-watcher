using System.Net;
using BluettiWatcher.Update;
using static BluettiWatcher.Tests.Update.Ux;

namespace BluettiWatcher.Tests.Update;

public sealed class UpdateFeedTests
{
    private const string Latest = "https://github.com/vitaliy-shatskiy/bluetti-watcher/releases/latest/download/update.json";
    private const string Asset = "https://release-assets.githubusercontent.com/a/b?sig=c%2Fd";

    private static async Task<(FeedAnswer Answer, FakeGitHub GitHub)> Check(Func<Uri, HttpResponseMessage> answer)
    {
        var gitHub = new FakeGitHub(answer);
        using var feed = new UpdateFeed(TimeProvider.System, Keys, gitHub);
        return (await feed.CheckAsync(CancellationToken.None), gitHub);
    }

    private static HttpResponseMessage Status(HttpStatusCode code) => new(code);

    [Fact]
    public async Task Check_SignedRelease_IsFoundThroughGitHubsRedirects()
    {
        byte[] file = UpdateJson(SignedText());
        const string tagged = "https://github.com/vitaliy-shatskiy/bluetti-watcher/releases/download/v2.2.1/update.json";
        var (answer, gitHub) = await Check(uri => uri.AbsoluteUri switch { Latest => Redirect(tagged), tagged => Redirect(Asset), _ => Bytes(file) });
        var found = Assert.IsType<FeedAnswer.Found>(answer);
        Assert.Equal(V221, found.Manifest.Version);
        Assert.Equal(file, found.UpdateJson.ToArray());
        Assert.Equal([Latest, tagged, Asset], gitHub.Addresses);
        Assert.All(gitHub.Seen, r => Assert.Equal("User-Agent: bluetti-watcher", r.Headers.ToString().Trim()));
    }

    [Theory]
    [InlineData("http://github.com/x")]
    [InlineData("https://github.com:8443/x")]
    [InlineData("https://api.github.com/x")]
    [InlineData("https://github.com.evil.example/x")]
    [InlineData("https://github.com@evil.example/x")]
    [InlineData("https://githubusercontent.com/x")]
    [InlineData("https://evilgithubusercontent.com/x")]
    [InlineData("https://evil.example/x.githubusercontent.com")]
    [InlineData("//evil.example/x")]
    [InlineData("file:///c:/x")]
    public async Task Check_RedirectOutOfGitHub_IsRefusedBeforeARequestLeaves(string to)
    {
        var (answer, gitHub) = await Check(_ => Redirect(to));
        Assert.Contains("refused", Assert.IsType<FeedAnswer.NoAnswer>(answer).Detail, StringComparison.Ordinal);
        Assert.Equal([Latest], gitHub.Addresses);
    }

    [Fact]
    public async Task Check_EndlessRedirects_End()
    {
        var (answer, gitHub) = await Check(_ => Redirect("/x"));
        Assert.Equal("too many redirects", Assert.IsType<FeedAnswer.NoAnswer>(answer).Detail);
        Assert.Equal(6, gitHub.Seen.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.Found)]   // a redirect that names no address
    [InlineData(null)]                   // no connection
    public async Task Check_NoAnswer_KeepsTheLastState(HttpStatusCode? status)
    {
        var (answer, _) = await Check(_ => status is { } s ? Status(s) : throw new HttpRequestException("no such host"));
        Assert.IsType<FeedAnswer.NoAnswer>(answer);
        var asked = UpdatePolicy.Asked(Offered(), Noon);
        Assert.Equal(Offered() with { TriedAt = Noon }, UpdatePolicy.Answered(asked, answer, Noon));
        // and the next try is the next daily one
        Assert.False(UpdatePolicy.CheckDue(asked, World(Noon.AddHours(23))));
        Assert.True(UpdatePolicy.CheckDue(asked, World(Noon.AddHours(24))));
    }

    [Fact]
    public async Task Check_ReleaseNotSignedYet_IsNoOfferAndNoError()
    {
        var (answer, _) = await Check(_ => Status(HttpStatusCode.NotFound));
        Assert.IsType<FeedAnswer.NoRelease>(answer);
        var state = UpdatePolicy.Answered(Offered(), answer, Noon);
        Assert.Equal((null, V221, Noon), (state.Latest, state.Highest, state.CheckedAt));
    }

    [Fact]
    public async Task Check_UntrustedRelease_IsRefusedWithItsReason()
    {
        var (answer, _) = await Check(_ => Bytes(UpdateJson(SignedText("2.3.0"), over: SignedText())));
        Assert.Equal("bad-signature", Assert.IsType<FeedAnswer.Refused>(answer).Problem.Code);
        Assert.Null(UpdatePolicy.Answered(Offered(), answer, Noon).Latest);
    }

    [Fact]
    public async Task Check_AnswerOver64Kb_IsNotRead()
    {
        var (answer, _) = await Check(_ => Bytes(new byte[(64 * 1024) + 1]));
        Assert.IsType<FeedAnswer.NoAnswer>(answer);
    }

    private static async Task<HttpResponseMessage> Never(Uri uri, CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        return Status(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Check_GitHubHangs_EndsAfter30Seconds()
    {
        var clock = new TimerClock(Noon);
        using var gitHub = new FakeGitHub(Never);
        using var feed = new UpdateFeed(clock, Keys, gitHub);
        var check = feed.CheckAsync(CancellationToken.None);
        var (due, fire) = await clock.Created;
        Assert.Equal(TimeSpan.FromSeconds(30), due);
        fire();
        Assert.Equal("no answer in time", Assert.IsType<FeedAnswer.NoAnswer>(await check).Detail);
    }

    [Fact]
    public async Task Check_ServiceStops_IsCancelledNotAnswered()
    {
        using var stop = new CancellationTokenSource();
        using var gitHub = new FakeGitHub(Never);
        using var feed = new UpdateFeed(TimeProvider.System, Keys, gitHub);
        var check = feed.CheckAsync(stop.Token);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check);
    }

    [Fact]
    public void NotesAddress_IsTheReleasesPage() =>
        Assert.Equal("https://github.com/vitaliy-shatskiy/bluetti-watcher/releases/tag/v2.2.1", UpdateFeed.NotesAddress(V221).AbsoluteUri);
}
