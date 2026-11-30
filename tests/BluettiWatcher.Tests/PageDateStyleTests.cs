using System.Text.Json;
using System.Text.RegularExpressions;

namespace BluettiWatcher.Tests;

/// <summary>One date style in the page's text: DD.MM.YYYY HH:mm, the time alone for today. Run in Jint over the page's own script.</summary>
public sealed partial class PageI18nTests
{
    [GeneratedRegex(@"\d{2}\.\d{2}\.\d{4} \d{2}:\d{2}")]
    private static partial Regex FullStamp();

    // a day after its time, or a day with no year
    [GeneratedRegex(@"\d{2}:\d{2} \d{2}\.\d{2}|(?<![\d.])\d{2}\.\d{2}(?![\d.])")]
    private static partial Regex OtherStamp();

    [Fact]
    public void RenderDtek_ATimeOfAnotherDay_HasItsWholeDateBeforeIt()
    {
        var r = PageDtekBannerTests.RunDtek("""
            const p = (o, mains) => { const x = paint(Object.assign(W(), o), mains); return x.dtekPill.html + x.dtekBody.html; };
            const next = { nextStart: '2026-11-28T18:00:00+02:00', nextEnd: '2026-11-29T02:00:00+02:00' };
            console.log(JSON.stringify({
              on: p({ ...next, return: null, batteryLasts: null }, true),
              off: p({ nextStart: '2026-11-26T22:00:00+02:00', nextEnd: '2026-11-28T01:00:00+02:00' }, null),
              early: p({ nextEnd: '2026-11-28T01:00:00+02:00' }, true),
              forecast: p({ return: '2026-11-28T01:00:00+02:00', socAtReturn: 17 }, false),
              battery: p({ ...next, overdue: true, overdueMin: 5, plannedReturn: '2026-11-27T11:55:00+02:00', batteryUntil: '2026-11-28T03:30:00+02:00' }, false),
              site: p({ update: '09:00 27.11.2026', outageStart: '11:30 27.11.2026', outageEnd: '2026-11-28 04:00:00', outageKind: 'x' }, null),
            }));
            """);
        string S(string k) => r.GetProperty(k).GetString()!;
        Assert.Contains("dtekOnUntil{\"at\":\"28.11.2026 18:00\"}", S("on"), StringComparison.Ordinal);
        Assert.Contains("dtekCutUntil{\"b\":\"29.11.2026 02:00\"}", S("on"), StringComparison.Ordinal);
        Assert.Contains("dtekFromTo{\"a\":\"26.11.2026 22:00\",\"b\":\"28.11.2026 01:00\"}", S("off"), StringComparison.Ordinal);
        Assert.Contains("dtekPlannedUntil{\"at\":\"28.11.2026 01:00\"}", S("early"), StringComparison.Ordinal);
        Assert.Contains("forecastLasts{\"at\":\"28.11.2026 01:00\",\"p\":17}", S("forecast"), StringComparison.Ordinal);
        Assert.Contains("batteryUntil{\"at\":\"28.11.2026 03:30\"}", S("battery"), StringComparison.Ordinal);
        Assert.Contains("\"u\":\"27.11.2026 09:00\"", S("site"), StringComparison.Ordinal);
        Assert.Contains("fromX{\"x\":\"27.11.2026 11:30\"}", S("site"), StringComparison.Ordinal);
        Assert.Contains("untilAt{\"at\":\"28.11.2026 04:00\"}", S("site"), StringComparison.Ordinal);
        foreach (var p in r.EnumerateObject())
            Assert.DoesNotMatch(OtherStamp(), FullStamp().Replace(p.Value.GetString()!, ""));
    }

    [Fact]
    public void ChartTip_OverDays_NamesTheWholeDate()
    {
        string test = NoRecentReading + """
            longCache[720] = { at: now0, gap: 2700000, rows }; longCache[168] = { at: now0, gap: 900000, rows };
            show();
            $('chart').onmousemove({ clientX: 100, clientY: 100 });
            const tip = $('tip').innerHTML;
            $('chart').onmousemove({ clientX: 1050, clientY: 100 });   // the silence since the last reading
            console.log(JSON.stringify([tip, $('tip').textContent]));
            """;
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), test)));
        Assert.Matches(@"^<b>\d{2}\.\d{2}\.\d{4} \d{2}:\d{2}</b>", doc.RootElement[0].GetString());
        Assert.Matches(@"^no data \d{2}\.\d{2}\.\d{4} \d{2}:\d{2}–", doc.RootElement[1].GetString());
    }
}
