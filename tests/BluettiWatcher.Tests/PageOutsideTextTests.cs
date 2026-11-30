namespace BluettiWatcher.Tests;

/// <summary>
/// Text from outside (the schedule site, the service) the page cannot read never stops the paint: run in Jint over the page's
/// own renderDtek (<see cref="PageDtekBannerTests.RunDtek"/>).
/// </summary>
public sealed class PageOutsideTextTests
{
    [Theory]
    [InlineData("2026-11-30T24:30:00+02:00")]
    [InlineData("2026-13-01T10:00:00Z")]
    [InlineData("TZ")]
    public void RenderDtek_UpdateLooksIsoButIsNoTime_TheCardIsPainted(string update)
    {
        var r = PageDtekBannerTests.RunDtek($$"""
            const o = paint(Object.assign(W(), { update: '{{update}}' }), null);
            console.log(JSON.stringify({ body: o.dtekBody.html, note: o.dtekNote !== undefined }));
            """);
        string body = r.GetProperty("body").GetString()!;
        Assert.Contains("scheduleLine", body, StringComparison.Ordinal);
        Assert.DoesNotContain("NaN", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Invalid", body, StringComparison.Ordinal);
        Assert.True(r.GetProperty("note").GetBoolean());   // the paint went to its last line
    }

    [Fact]
    public void RenderDtek_OutageTimesLookIsoButAreNoTime_TheCardIsPainted()
    {
        var r = PageDtekBannerTests.RunDtek("""
            const o = paint(Object.assign(W(), { outageKind: 'planned', outageStart: '2026-11-27T25:00:00+02:00', outageEnd: '2026-11-27T99:00Z' }), null);
            console.log(JSON.stringify({ body: o.dtekBody.html, note: o.dtekNote !== undefined }));
            """);
        Assert.Contains("siteSays", r.GetProperty("body").GetString()!, StringComparison.Ordinal);
        Assert.True(r.GetProperty("note").GetBoolean());
    }

    [Fact]
    public void RenderDtek_IntervalWithUnreadableTimes_TheReadableOnesAreDrawn()
    {
        var r = PageDtekBannerTests.RunDtek("""
            const w = W(); w.windows[0].intervals.push({ start: 'soon', end: '2026-11-27T25:00:00+02:00', queues: ['GPV1.1'] });
            const o = paint(w, null);
            console.log(JSON.stringify({ list: o.dtekGrid.html, note: o.dtekNote !== undefined }));
            """);
        Assert.Contains("10:00", r.GetProperty("list").GetString()!, StringComparison.Ordinal);
        Assert.True(r.GetProperty("note").GetBoolean());
    }
}
