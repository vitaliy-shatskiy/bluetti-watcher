using System.Text.Json;

namespace BluettiWatcher.Tests;

/// <summary>
/// No fact is reachable by a mouse only: the charts and the ring answer the keyboard and a tap, a card's explanation is its own
/// line, what really happened in the schedule's past hours is text. Run in Jint over the whole page script.
/// </summary>
public sealed partial class PageI18nTests
{
    private const string History = NoRecentReading + """
        longCache[720] = { at: now0, gap: 2700000, rows }; longCache[168] = { at: now0, gap: 900000, rows };
        const attrs = {}; for (const id of ['chart', 'hours', 'ring']) { attrs[id] = {}; $(id).setAttribute = (k, v) => { attrs[id][k] = String(v); }; }
        const key = (id, k) => { let stopped = false; $(id).onkeydown({ key: k, preventDefault() { stopped = true; } }); return stopped; };
        """;

    [Fact]
    public void Chart_Keyboard_WalksTheReadingsAndSaysEach()
    {
        string test = History + """
            show();
            const out = { role: attrs.chart.role, tab: attrs.chart.tabindex, label: attrs.chart['aria-label'], max: attrs.chart['aria-valuemax'], before: attrs.chart['aria-valuetext'] };
            $('chart').onfocus();
            out.last = [$('tip').style.display, $('tip').textContent, attrs.chart['aria-valuetext']];
            out.home = key('chart', 'Home'); out.first = attrs.chart['aria-valuetext']; out.left = key('chart', 'ArrowLeft'); out.still = attrs.chart['aria-valuenow'];
            key('chart', 'ArrowRight'); out.second = attrs.chart['aria-valuenow'];
            key('chart', 'End'); out.end = attrs.chart['aria-valuetext'] === out.last[2];
            out.tab2 = key('chart', 'Tab');   // the Tab key stays the page's
            $('chart').onblur(); out.blur = $('tip').style.display;
            console.log(JSON.stringify(out));
            """;
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), test)));
        var r = doc.RootElement;
        string S(string k) => r.GetProperty(k).GetString()!;
        Assert.Equal(("slider", "0", "120"), (S("role"), S("tab"), S("max")));
        Assert.Equal("Battery percent and load over time", S("label"));
        Assert.Matches(@"^\d{2}\.\d{2}\.\d{4} \d{2}:\d{2}, 40%, 320 W, on battery$", S("before"));   // rows[120]: 40 %, 200 + 120 W
        Assert.Equal(S("before"), r.GetProperty("last")[2].GetString());
        Assert.Equal("block", r.GetProperty("last")[0].GetString());
        Assert.Equal(S("before").Replace(", ", "\n", StringComparison.Ordinal), r.GetProperty("last")[1].GetString());
        Assert.True(r.GetProperty("home").GetBoolean());
        Assert.Contains("40%, 200 W, on battery", S("first"), StringComparison.Ordinal);
        Assert.Equal(("0", true), (S("still"), r.GetProperty("left").GetBoolean()));
        Assert.Equal("2", S("second"));   // 121 readings: an arrow steps a sixtieth of them
        Assert.True(r.GetProperty("end").GetBoolean());
        Assert.False(r.GetProperty("tab2").GetBoolean());
        Assert.Equal("none", S("blur"));
    }

    [Fact]
    public void EnergyPerHour_KeyboardAndTap_SayEachHour()
    {
        string test = History + """
            const fresh = rows.map((r) => ({ ...r, t: r.t + 30 * 3600000 - 60000 }));
            longCache[720] = { at: now0, gap: 2700000, rows: fresh }; longCache[168] = { at: now0, gap: 900000, rows: fresh };
            show();
            $('hours').onfocus(); key('hours', 'ArrowLeft');
            const said = attrs.hours['aria-valuetext'];
            tapTip({ target: { closest: (s) => (s === '[title],[data-tip]' ? { title: undefined, dataset: { tip: 'tapped bar' } } : null) }, clientX: 5, clientY: 5 });
            console.log(JSON.stringify([attrs.hours.role, said, html('hours').includes(`data-tip="${said}"`), $('tip').textContent, $('tip').style.display]));
            """;
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), test)));
        var r = doc.RootElement;
        Assert.Equal("slider", r[0].GetString());
        Assert.Matches(@"^\d{2}:00, \d+ Wh$", r[1].GetString());
        Assert.True(r[2].GetBoolean());
        Assert.Equal(("tapped bar", "block"), (r[3].GetString(), r[4].GetString()));
    }

    [Fact]
    public void TapTip_OnTheChart_ShowsTheReadingUnderTheFingerAndElsewhereHidesIt()
    {
        string test = History + """
            show();
            tapTip({ target: { closest: (s) => (s.includes('#chart') ? $('chart') : null) }, clientX: 100, clientY: 100 });
            const out = [$('tip').style.display, /%/.test($('tip').innerHTML)];
            tapTip({ target: { closest: () => null }, clientX: 1, clientY: 1 });
            out.push($('tip').style.display);
            console.log(JSON.stringify(out));
            """;
        Assert.Equal("""["block",true,"none"]""", RunScript(WholePage(Page(), test)));
    }

    [Fact]
    public void Ring_Keyboard_ListsTheZonesItsHoverNames()
    {
        Assert.Matches("<svg id=\"ring\"[^>]*tabindex=\"0\"", Page());
        Assert.DoesNotMatch("<svg id=\"ring\"[^>]*aria-hidden", Page());
        string test = History + FreshReading + """
            lastNow.thresholds.warnAt = 7; show(); $('ring').onfocus();
            const out = { label: attrs.ring['aria-label'], tip: $('tip').textContent, shown: $('tip').style.display,
              want: [t('ringOk', { a: 20 }), t('ringEmergency', { a: 10, b: 20 }), t('ringStop', { a: 7, b: 10 }), t('ringWarn', { a: 5, b: 7 }), t('ringHibernate', { b: 5 })] };
            $('ring').onblur(); out.after = $('tip').style.display;
            console.log(JSON.stringify(out));
            """;
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), test)));
        var r = doc.RootElement;
        string[] want = [.. r.GetProperty("want").EnumerateArray().Select(e => e.GetString()!)];
        Assert.Equal(string.Join('\n', want), r.GetProperty("tip").GetString());
        Assert.Equal(string.Join(", ", want), r.GetProperty("label").GetString());
        Assert.Equal(("block", "none"), (r.GetProperty("shown").GetString(), r.GetProperty("after").GetString()));
    }

    [Fact]
    public void Cards_Explanations_AreTheirOwnLineNotATooltip()
    {
        string main = MainMarkup();
        Assert.DoesNotMatch("<h2[^>]*data-i18n-title", main);
        Assert.Contains("<div class=\"note\" data-i18n=\"hoursTip\"></div>", main, StringComparison.Ordinal);
        Assert.Equal("[true,true]", RunScript(WholePage(Page(), History + "show(); console.log(JSON.stringify([html('loadStats').includes(t('loadTip')), html('loadStats').includes(t('cyclesTip'))]));")));
    }

    [Fact]
    public void Schedule_PastHours_WhatHappenedIsTextInDetails()
    {
        // 27.11.2026 06:00 Kyiv: power on to 02:00, off to 05:00, then no reading; the hour cells say it on hover only
        string test = PageDtekBannerTests.Fixture.Replace("10, 27, 10, 0", "10, 27, 4, 0", StringComparison.Ordinal) + """
            const RealDate = Date;
            Date = class extends RealDate { constructor(...a) { if (a.length) super(...a); else super(NOW); } static now() { return NOW; } };
            const day0 = RealDate.UTC(2026, 10, 26, 22, 0), hist = [];
            for (let m = 0; m < 300; m++) hist.push({ at: new RealDate(day0 + m * 60000).toISOString(), soc: 50, mains: m < 120 });
            renderDtek(W(), { hibernateAt: 10 }, null, hist);
            const h = $('dtekHours').innerHTML, s = [['00:00', '02:00', 'dtekWasOn'], ['02:00', '05:00', 'dtekWasOff'], ['05:00', '06:00', 'noData']].map(([a, b, w]) => h.indexOf(`<span>${t('dtekFact', { a, b, w: t(w) })}</span>`));
            const out = [s[0] > 0, s[1] > s[0], s[2] > s[1], h.includes(t('dtekSoFar'))];
            renderDtek(W(), { hibernateAt: 10 }, null, null);
            console.log(JSON.stringify([...out, $('dtekHours').innerHTML.includes(t('dtekSoFar'))]));
            """;
        Assert.Equal("[true,true,true,true,false]", RunScript(WholePage(Page(), test), "Europe/Kyiv"));
    }
}
