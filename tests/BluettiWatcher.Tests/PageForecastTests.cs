namespace BluettiWatcher.Tests;

/// <summary>The charge at the planned return: one line under the banner in place of the lasts chip; the Output tile stays.</summary>
public sealed class PageForecastTests
{
    /// <summary>The card says each thing once: Details holds only what the lines above it do not.</summary>
    [Fact]
    public void Details_do_not_repeat_the_queue_the_outage_or_the_days_named_above()
    {
        var r = PageDtekBannerTests.RunDtek("""
            const p = (o, mains) => { const x = paint(Object.assign(W(), o), mains); return { body: x.dtekBody.html, hours: x.dtekHours.html }; };
            const later = { nextStart: "2026-11-27T18:00:00+02:00", nextEnd: "2026-11-27T20:00:00+02:00" };
            console.log(JSON.stringify({
              cut: p({ socAtReturn: 42 }, false),
              on: p({ ...later, return: null, batteryLasts: null }, true),
              none: p({ nextStart: null, nextEnd: null, return: null, batteryLasts: null }, true),
              unplanned: p({ ...later, return: "2026-11-27T15:30:00+02:00", socAtReturn: 17 }, false),
              overdue: p({ ...later, return: null, overdue: true, overdueMin: 5, plannedReturn: "2026-11-27T11:55:00+02:00" }, false),
              otherReturn: p({ return: "2026-11-27T13:00:00+02:00", socAtReturn: 42 }, false),
              set: p({ queue: null, queueSet: ["GPV1.1", "GPV4.1"], queues: ["GPV1.1", "GPV4.1"], nextQueues: ["GPV4.1"],
                windows: [{ queue: "GPV1.1+GPV4.1", today: "10:00-14:00", tomorrow: "", intervals: [iv(27, "10:00", "14:00", "GPV4.1")] }] }, false) }));
            """);
        string Body(string k) => r.GetProperty(k).GetProperty("body").GetString()!;
        // the number of the queue, the planned outage, its end and the two days stand above Details already
        foreach (string k in new[] { "cut", "on", "none" })
        {
            foreach (string twice in new[] { "1.1", "nextOutage", "expectedReturn", "27.11.2026</span>", "28.11.2026</span>" })
                Assert.DoesNotContain(twice, Body(k), StringComparison.Ordinal);
            Assert.DoesNotContain("queue 1.1", r.GetProperty(k).GetProperty("hours").GetString()!, StringComparison.Ordinal);
            Assert.Contains("originManual", Body(k), StringComparison.Ordinal);   // where the queue came from is said nowhere else
        }
        // the banner speaks of the cut under way, so the next planned one stays
        Assert.Contains("nextOutage", Body("unplanned"), StringComparison.Ordinal);
        Assert.Contains("nextOutage", Body("overdue"), StringComparison.Ordinal);
        Assert.Contains("expectedReturn", Body("unplanned"), StringComparison.Ordinal);
        Assert.Contains("expectedReturn", Body("otherReturn"), StringComparison.Ordinal);   // not the end the banner names
        // several queues: which one each interval came from is only here
        Assert.Contains("10:00-14:00: 4.1", Body("set"), StringComparison.Ordinal);
        Assert.Contains("nextOutage", Body("set"), StringComparison.Ordinal);
    }

    /// <summary>The list and the grid draw outages alone: what else a day says stays in Details.</summary>
    [Fact]
    public void Details_keep_the_possible_and_unknown_hours_and_the_day_of_a_queue_not_held_today()
    {
        var r = PageDtekBannerTests.RunDtek("""
            const p = (win, o) => paint(Object.assign(W(), { windows: [Object.assign({ queue: "GPV1.1", today: "", tomorrow: "", intervals: [] }, win)] }, o), null).dtekBody.html;
            const quiet = { nextStart: null, nextEnd: null, return: null, batteryLasts: null };
            console.log(JSON.stringify({
              possible: p({ today: "possible 18:00-20:00" }, quiet),
              unknown: p({ today: "10:00-14:00, unknown 15:00-16:00", intervals: [iv(27, "10:00", "14:00")] }),
              set: p({ queue: "GPV1.1+GPV4.1", today: "possible 18:00-20:00" }, { ...quiet, queue: null, queueSet: ["GPV1.1", "GPV4.1"], queues: ["GPV1.1", "GPV4.1"] }),
              tomorrow: p({ tomorrow: "06:00-09:00", intervals: [iv(28, "06:00", "09:00")] }, quiet) }));
            """);
        string Body(string k) => r.GetProperty(k).GetString()!;
        Assert.Contains("possible 18:00-20:00", Body("possible"), StringComparison.Ordinal);
        Assert.Contains("unknown 15:00-16:00", Body("unknown"), StringComparison.Ordinal);
        Assert.Contains("possible 18:00-20:00", Body("set"), StringComparison.Ordinal);
        Assert.Contains("06:00-09:00", Body("tomorrow"), StringComparison.Ordinal);
    }

    [Fact]
    public void Forecast_line_replaces_the_lasts_chip_and_the_output_tile_stays()
    {
        var r = PageDtekBannerTests.RunDtek("""
            const p = (w, mains) => { const o = paint(w, mains); return { pill: o.dtekPill.html, body: o.dtekBody.html }; };
            const unplanned = Object.assign(W(), { nextStart: '2026-11-27T18:00:00+02:00', nextEnd: '2026-11-27T20:00:00+02:00', return: '2026-11-27T15:30:00+02:00', batteryLasts: 'yes', socAtReturn: 17 });
            console.log(JSON.stringify({
              lasts: p(Object.assign(W(), { socAtReturn: 42 }), false),
              notLasts: p(Object.assign(W(), { batteryLasts: 'no', socAtReturn: 0 }), false),
              unknownSoc: p(Object.assign(W(), { socAtReturn: null }), false),
              unknownLasts: p(Object.assign(W(), { batteryLasts: 'unknown', socAtReturn: null }), false),
              unplanned: p(unplanned, false) }));
            """);
        string Pill(string k) => r.GetProperty(k).GetProperty("pill").GetString()!;
        string Body(string k) => r.GetProperty(k).GetProperty("body").GetString()!;
        // one line under the banner, after it, and no chip in the banner or the details
        string lasts = Pill("lasts");
        Assert.Contains("<div class=\"dfc ok\">forecastLasts{\"at\":\"14:00\",\"p\":42}</div>", lasts, StringComparison.Ordinal);
        Assert.True(lasts.IndexOf("dtekBannerOff", StringComparison.Ordinal) < lasts.IndexOf("class=\"dfc", StringComparison.Ordinal));
        Assert.Equal(lasts.IndexOf("</div><div class=\"dfc", StringComparison.Ordinal), lasts.IndexOf("</div>", StringComparison.Ordinal));   // under the banner, not inside it
        Assert.DoesNotContain("lastsYes", lasts + Body("lasts"), StringComparison.Ordinal);
        Assert.Contains("<div class=\"dfc bad\">forecastNotLasts{\"at\":\"14:00\"}</div>", Pill("notLasts"), StringComparison.Ordinal);
        Assert.DoesNotContain("lastsNo", Pill("notLasts") + Body("notLasts"), StringComparison.Ordinal);
        // an unplanned outage takes the line too, at the expected return
        Assert.Contains("dtekUnplanned", Pill("unplanned"), StringComparison.Ordinal);
        Assert.Contains("forecastLasts{\"at\":\"15:30\",\"p\":17}", Pill("unplanned"), StringComparison.Ordinal);
        // the charge unknown: the chip as before, no line
        foreach (string k in new[] { "unknownSoc", "unknownLasts" }) Assert.DoesNotContain("dfc", Pill(k), StringComparison.Ordinal);
        Assert.Contains("lastsYes", Pill("unknownSoc"), StringComparison.Ordinal);
        Assert.Contains("lastsUnknown", Pill("unknownLasts"), StringComparison.Ordinal);
        // the Output tile stays where it was
        Assert.Contains("<div class=\"k\" data-i18n=\"output\"></div><div class=\"v\" id=\"volt\"></div>", PageI18nTests.Page(), StringComparison.Ordinal);
        var (en, uk) = PageI18nTests.Dictionaries(PageI18nTests.Page().Replace("\r\n", "\n", StringComparison.Ordinal));
        foreach (string k in new[] { "forecastLasts", "forecastNotLasts" }) Assert.True(en.Contains(k) && uk.Contains(k), k);
    }
}
