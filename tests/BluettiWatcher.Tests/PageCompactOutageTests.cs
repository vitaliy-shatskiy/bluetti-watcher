namespace BluettiWatcher.Tests;

/// <summary>The schedule card: a compact list of the outage windows on top, the 24-hour grid with its tabs and legend inside Details.</summary>
public sealed class PageCompactOutageTests
{
    [Fact]
    public void Compact_list_is_on_top_and_the_grid_sits_in_details()
    {
        // markup: the list above Details, the grid inside it before the detail rows; the card stays above the battery chart
        string page = PageI18nTests.Page();
        int list = page.IndexOf("id=\"dtekGrid\"", StringComparison.Ordinal), more = page.IndexOf("<details id=\"dtekMore\">", StringComparison.Ordinal);
        int hours = page.IndexOf("id=\"dtekHours\"", StringComparison.Ordinal), body = page.IndexOf("id=\"dtekBody\"", StringComparison.Ordinal);
        int end = page.IndexOf("</details>", more, StringComparison.Ordinal), chart = page.IndexOf("data-i18n=\"batteryAndLoad\"", StringComparison.Ordinal);
        Assert.True(list > 0 && list < more && more < hours && hours < body && body < end && page.IndexOf("id=\"dtekCard\"", StringComparison.Ordinal) < list && end < chart,
            $"list {list}, details {more}, grid {hours}, rows {body}, details end {end}, chart {chart}");

        var r = PageDtekBannerTests.RunDtek("""
            const w = Object.assign(W(), { queue: null, queues: ['GPV1.1', 'GPV4.1'], windows: [
              { queue: 'GPV1.1', today: '10:00-14:00, 22:00-00:00', tomorrow: 'no cuts', intervals: [iv(27, '10:00', '14:00'), { start: '2026-11-27T22:00:00+02:00', end: '2026-11-28T00:00:00+02:00', queues: ['GPV1.1'] }] },
              { queue: 'GPV4.1', today: '06:00-09:00', tomorrow: '', intervals: [iv(27, '06:00', '09:00', 'GPV4.1')] }] });
            const o = paint(w, null), one = paint(W(), null);
            console.log(JSON.stringify({ list: o.dtekGrid.html, hours: o.dtekHours.html, single: one.dtekGrid.html }));
            """);
        string html = r.GetProperty("list").GetString()!, grid = r.GetProperty("hours").GetString()!, single = r.GetProperty("single").GetString()!;
        // per queue, today then tomorrow, times only; a window to midnight ends at 24:00
        string[] inOrder =
        [
            "queue 1.1", "dtekTodayDay{\"d\":\"27.11\"}", "dtekFromTo{\"a\":\"10:00\",\"b\":\"14:00\"}", "dtekFromTo{\"a\":\"22:00\",\"b\":\"24:00\"}",
            "dtekTomorrowDay{\"d\":\"28.11\"}", "outageDayNone",
            "queue 4.1", "dtekTodayDay{\"d\":\"27.11\"}", "dtekFromTo{\"a\":\"06:00\",\"b\":\"09:00\"}", "dtekTomorrowDay{\"d\":\"28.11\"}", "noData",
        ];
        int at = 0;
        foreach (string part in inOrder)
        {
            int i = html.IndexOf(part, at, StringComparison.Ordinal);
            Assert.True(i >= 0, $"'{part}' not found after offset {at} in: {html}");
            at = i + part.Length;
        }
        Assert.DoesNotContain("dgrid", html, StringComparison.Ordinal);
        // one queue: no queue heading in the list (the grid in Details names it)
        Assert.DoesNotContain("queue 1.1", single, StringComparison.Ordinal);
        Assert.Contains("dtekFromTo{\"a\":\"18:00\",\"b\":\"20:00\"}", single, StringComparison.Ordinal);
        // the grid, its tabs and its legend now sit in Details
        Assert.Contains("class=\"dgrid\"", grid, StringComparison.Ordinal);
        Assert.Contains("id=\"dtekTabs\"", grid, StringComparison.Ordinal);
        Assert.Contains("class=\"slegend\"", grid, StringComparison.Ordinal);
        var (en, uk) = PageI18nTests.Dictionaries(page.Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.True(en.Contains("outageDayNone") && uk.Contains("outageDayNone"));
    }

    [Fact]
    public void RenderDtek_ScheduleWithoutTheHouseQueue_SaysSoOnceInsteadOfNoData()
    {
        // the schedule in use covers today (state ok) but holds no row for the followed queue: both its days come back ""
        var r = PageDtekBannerTests.RunDtek("""
            const missing = { queue: 'GPV1.1', today: '', tomorrow: '', intervals: [] };
            const one = paint(Object.assign(W(), { nextStart: null, nextEnd: null, windows: [missing] }), null);
            const two = paint(Object.assign(W(), { queue: null, queues: ['GPV1.1', 'GPV4.1'], nextStart: null, nextEnd: null,
              windows: [missing, { queue: 'GPV4.1', today: '06:00-09:00', tomorrow: '', intervals: [iv(27, '06:00', '09:00', 'GPV4.1')] }] }), null);
            const none = paint(Object.assign(W(), { state: 'none', nextStart: null, nextEnd: null, windows: [missing] }), null);
            const cut = paint(Object.assign(W(), { nextStart: null, nextEnd: null, windows: [missing] }), false);
            console.log(JSON.stringify({ one: one.dtekGrid.html, oneBanner: one.dtekPill.html, two: two.dtekGrid.html, twoBanner: two.dtekPill.html,
              none: none.dtekGrid.html, cut: cut.dtekGrid.html, cutBanner: cut.dtekPill.html }));
            """);
        const string Line = "dtekQueueNotInSchedule{\"q\":\"1.1\"}";
        string one = r.GetProperty("one").GetString()!, two = r.GetProperty("two").GetString()!;
        // no outage known for the house: the banner names the missing queue instead of "no outages", the list does not repeat it
        Assert.Equal($"<div class=\"dban\"><b class=\"dim\">{Line}</b></div>", r.GetProperty("oneBanner").GetString());
        Assert.Equal("", one);
        // among several queues: the banner names the missing one once, the other queue keeps its days with its heading
        Assert.Equal($"<div class=\"dban\"><b class=\"dim\">{Line}</b></div>", r.GetProperty("twoBanner").GetString());
        Assert.DoesNotContain(Line, two, StringComparison.Ordinal);
        Assert.DoesNotContain("queue 1.1", two, StringComparison.Ordinal);
        // a banner of its own (an outage the schedule does not have): the list says it, once
        Assert.DoesNotContain(Line, r.GetProperty("cutBanner").GetString()!, StringComparison.Ordinal);
        string cut = r.GetProperty("cut").GetString()!;
        Assert.Contains(Line, cut, StringComparison.Ordinal);
        Assert.DoesNotContain("noData", cut, StringComparison.Ordinal);
        Assert.DoesNotContain("dtekTodayDay", cut, StringComparison.Ordinal);
        Assert.Contains("queue 4.1", two, StringComparison.Ordinal);
        Assert.Contains("dtekFromTo{\"a\":\"06:00\",\"b\":\"09:00\"}", two, StringComparison.Ordinal);
        // no schedule at all: the card's state says it, no claim about the queue
        Assert.DoesNotContain("dtekQueueNotInSchedule", r.GetProperty("none").GetString()!, StringComparison.Ordinal);
        var (en, uk) = PageI18nTests.Dictionaries(PageI18nTests.Page().Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.True(en.Contains("dtekQueueNotInSchedule") && uk.Contains("dtekQueueNotInSchedule"));
    }
}
