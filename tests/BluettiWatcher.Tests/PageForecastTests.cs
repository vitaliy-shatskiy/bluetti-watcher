namespace BluettiWatcher.Tests;

/// <summary>The charge at the planned return: one line under the banner in place of the lasts chip; the Output tile stays.</summary>
public sealed class PageForecastTests
{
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
