namespace BluettiWatcher.Tests;

/// <summary>The schedule card: the 24-hour grid with its day buttons and legend in sight, the same days as text inside Details.</summary>
public sealed class PageCompactOutageTests
{
    [Fact]
    public void The_grid_is_in_sight_and_the_times_as_text_sit_in_details()
    {
        // markup: the grid above Details, the detail rows inside it; the card stays above the battery chart
        string page = PageI18nTests.Page();
        int list = page.IndexOf("id=\"dtekGrid\"", StringComparison.Ordinal), more = page.IndexOf("<details id=\"dtekMore\">", StringComparison.Ordinal);
        int body = page.IndexOf("id=\"dtekBody\"", StringComparison.Ordinal);
        int end = page.IndexOf("</details>", more, StringComparison.Ordinal), chart = page.IndexOf("data-i18n=\"batteryAndLoad\"", StringComparison.Ordinal);
        Assert.True(list > 0 && list < more && more < body && body < end && page.IndexOf("id=\"dtekCard\"", StringComparison.Ordinal) < list && end < chart,
            $"grid {list}, details {more}, rows {body}, details end {end}, chart {chart}");

        var r = PageDtekBannerTests.RunDtek("""
            const w = Object.assign(W(), { queue: null, queues: ['GPV1.1', 'GPV4.1'], windows: [
              { queue: 'GPV1.1', today: '10:00-14:00, 22:00-00:00', tomorrow: 'no cuts', intervals: [iv(27, '10:00', '14:00'), { start: '2026-11-27T22:00:00+02:00', end: '2026-11-28T00:00:00+02:00', queues: ['GPV1.1'] }] },
              { queue: 'GPV4.1', today: '06:00-09:00', tomorrow: '', intervals: [iv(27, '06:00', '09:00', 'GPV4.1')] }] });
            const o = paint(w, null), one = paint(W(), null), next = paint(w, null, null, '28.11.2026'), stuck = paint(W(), null, null, '28.11.2026');
            // picked yesterday: that date is today now, and the grid stays on today though tomorrow is known
            const rolled = paint(w, null, null, '27.11.2026');
            console.log(JSON.stringify({ list: o.dtekBody.html, grid: o.dtekGrid.html, single: one.dtekBody.html, singleGrid: one.dtekGrid.html, next: next.dtekTabs.html, stuck: stuck.dtekTabs.html, tomorrow: next.dtekGrid.html, today: stuck.dtekGrid.html, rolled: rolled.dtekTabs.html }));
            """);
        string html = r.GetProperty("list").GetString()!, single = r.GetProperty("single").GetString()!;
        // per queue, today then tomorrow, times only; a window to midnight ends at 24:00
        string[] inOrder =
        [
            "1.1, 27.11.2026", "dtekFromTo{\"a\":\"10:00\",\"b\":\"14:00\"}", "dtekFromTo{\"a\":\"22:00\",\"b\":\"24:00\"}", "1.1, 28.11.2026", "outageDayNone",
            "4.1, 27.11.2026", "dtekFromTo{\"a\":\"06:00\",\"b\":\"09:00\"}",
        ];
        int at = 0;
        foreach (string part in inOrder)
        {
            int i = html.IndexOf(part, at, StringComparison.Ordinal);
            Assert.True(i >= 0, $"'{part}' not found after offset {at} in: {html}");
            at = i + part.Length;
        }
        // one grid per queue under its heading, one legend; one queue needs no heading, and its days no number
        string grid = r.GetProperty("grid").GetString()!, singleGrid = r.GetProperty("singleGrid").GetString()!;
        Assert.Equal(3, grid.Split("class=\"dgrid\"").Length);
        Assert.Equal(2, grid.Split("class=\"dlegend\"").Length);
        Assert.Contains("queue 1.1", grid, StringComparison.Ordinal);
        Assert.Contains("queue 4.1", grid, StringComparison.Ordinal);
        Assert.Equal(2, singleGrid.Split("class=\"dgrid\"").Length);
        Assert.DoesNotContain("queue 1.1", singleGrid, StringComparison.Ordinal);
        Assert.Contains("dtekCutsToday", single, StringComparison.Ordinal);
        Assert.Contains("data-day=\"today\" aria-pressed=\"true\">", r.GetProperty("rolled").GetString()!, StringComparison.Ordinal);
        // tomorrow opens when the schedule holds it; without it the button is off and the grid stays on today
        Assert.Contains("data-day=\"tomorrow\" aria-pressed=\"true\">", r.GetProperty("next").GetString()!, StringComparison.Ordinal);
        Assert.Contains("data-day=\"today\" aria-pressed=\"true\">", r.GetProperty("stuck").GetString()!, StringComparison.Ordinal);
        Assert.Contains("data-day=\"tomorrow\" aria-pressed=\"false\" disabled title=\"noData\">", r.GetProperty("stuck").GetString()!, StringComparison.Ordinal);
        Assert.DoesNotContain("<div class=\"c off", r.GetProperty("tomorrow").GetString()!, StringComparison.Ordinal);
        Assert.Contains("<div class=\"c off", r.GetProperty("today").GetString()!, StringComparison.Ordinal);
        // a day the schedule does not hold is the button's business: no "no data" row in Details
        Assert.DoesNotContain("dtekCutsTomorrow", single, StringComparison.Ordinal);
        Assert.Contains("dtekFromTo{\"a\":\"18:00\",\"b\":\"20:00\"}", single, StringComparison.Ordinal);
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
        // no outage known for the house: the banner names the missing queue instead of "no outages", the grid does not repeat it
        Assert.Equal($"<div class=\"dban\"><b class=\"dim\">{Line}</b></div>", r.GetProperty("oneBanner").GetString());
        Assert.DoesNotContain(Line, one, StringComparison.Ordinal);
        Assert.DoesNotContain("dtekPowerOn", one, StringComparison.Ordinal);   // no plan known is not "power on"
        // among several queues: the banner names the missing one once, the other queue keeps its grid with its heading
        Assert.Equal($"<div class=\"dban\"><b class=\"dim\">{Line}</b></div>", r.GetProperty("twoBanner").GetString());
        Assert.DoesNotContain(Line, two, StringComparison.Ordinal);
        Assert.DoesNotContain("queue 1.1", two, StringComparison.Ordinal);
        // a banner of its own (an outage the schedule does not have): the line above the grid says it, once
        Assert.DoesNotContain(Line, r.GetProperty("cutBanner").GetString()!, StringComparison.Ordinal);
        string cut = r.GetProperty("cut").GetString()!;
        Assert.Contains(Line, cut, StringComparison.Ordinal);
        Assert.Contains("queue 4.1", two, StringComparison.Ordinal);
        Assert.Contains("dtekFact{\"a\":\"06:00\",\"b\":\"07:00\",\"w\":\"legendPlanned\"}".Replace("\"", "&#34;", StringComparison.Ordinal), two, StringComparison.Ordinal);
        // no schedule at all: the card's state says it, no claim about the queue
        Assert.DoesNotContain("dtekQueueNotInSchedule", r.GetProperty("none").GetString()!, StringComparison.Ordinal);
        var (en, uk) = PageI18nTests.Dictionaries(PageI18nTests.Page().Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.True(en.Contains("dtekQueueNotInSchedule") && uk.Contains("dtekQueueNotInSchedule"));
    }
}
