using System.Text.Json;

namespace BluettiWatcher.Tests;

/// <summary>
/// No reading in the last 26 hours (no station chosen yet, or a station silent that long) while the stored history holds rows:
/// the history's cards draw from it, the live tiles stay as they are. Run in Jint over the whole page script.
/// </summary>
public sealed partial class PageI18nTests
{
    private const string NoRecentReading = """
        const now0 = Date.now(), rows = [];
        // 30 hours of 15-minute averages, the newest 30 hours old: none of it in the 26 h the page reads each minute
        for (let i = 0; i <= 120; i++) rows.push({ t: now0 - 60 * 3600000 + i * 900000, soc: 40 + (i % 40), load: 200 + i, inp: 0, mains: i % 30 > 4, volt: 230, hz: 50 });
        localStorage.getItem = (k) => (k === 'station.range' ? '720' : null);
        lastRows = [];
        lastNow = { type: '', capacityWh: 2048, thresholds: { stopAt: 10, emergencyAt: 20, warnAt: 15, hibernateAt: 5 }, notes: [], note: '', dtekWatcher: { state: 'off', notes: [] } };
        const html = (id) => { const v = $(id).innerHTML; return typeof v === 'string' ? v : null; };
        """;

    [Fact]
    public void Render_NoReadingIn26Hours_HistoryCardsDrawFromTheStoredHistory()
    {
        string test = NoRecentReading + """
            longCache[720] = { at: now0, gap: 2700000, rows }; longCache[168] = { at: now0, gap: 900000, rows };
            show();
            console.log(JSON.stringify({ chart: html('chart'), hours: html('hours'), stats: html('loadStats'), cuts: html('cuts'),
              load: html('load'), pct: typeof $('pct').textContent === 'string' }));
            """;
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), test)));
        var r = doc.RootElement;
        Assert.Contains("class=\"socl\"", r.GetProperty("chart").GetString(), StringComparison.Ordinal);   // 30 d: the battery line
        Assert.Contains("class=\"hbar\"", r.GetProperty("hours").GetString(), StringComparison.Ordinal);
        Assert.Contains("class=\"rowbar\"", r.GetProperty("stats").GetString(), StringComparison.Ordinal);
        Assert.Contains("<tr>", r.GetProperty("cuts").GetString(), StringComparison.Ordinal);
        // the live tiles are not written: no reading to show
        Assert.Equal(JsonValueKind.Null, r.GetProperty("load").ValueKind);
        Assert.False(r.GetProperty("pct").GetBoolean());
    }

    [Fact]
    public void Render_LastReadingOld_CyclesCardMakesNoRightNowClaim()
    {
        // the history ends above the idle load: an open cycle at its last row
        string test = NoRecentReading + """
            longCache[720] = { at: now0, gap: 2700000, rows }; longCache[168] = { at: now0, gap: 900000, rows };
            show();
            const out = { old: html('loadStats').includes(t('cycNow')) };
            // the same history ending a minute ago: the row is back
            const fresh = rows.map((r) => ({ ...r, t: r.t + 30 * 3600000 - 60000 }));
            longCache[720] = { at: now0, gap: 2700000, rows: fresh }; longCache[168] = { at: now0, gap: 900000, rows: fresh };
            show();
            out.fresh = html('loadStats').includes(t('cycNow'));
            console.log(JSON.stringify(out));
            """;
        Assert.Equal("""{"old":false,"fresh":true}""", RunScript(WholePage(Page(), test)));
    }

    // a reading of 30 seconds ago, mains on: the live tiles have something to show
    private const string FreshReading = """
        lastRows = [{ at: new Date(now0 - 30000).toISOString(), soc: 40, outAc: 100, outDc: 0, inAc: 0, inDc: 0, mains: true, volt: 230, hz: 50 }];
        """;

    [Fact]
    public void Render_NoReadingIn26Hours_RingAndLiveTilesHidden()
    {
        string test = NoRecentReading + """
            longCache[720] = { at: now0, gap: 2700000, rows }; longCache[168] = { at: now0, gap: 900000, rows };
            show();
            const top = $('ring').parentNode.parentNode, out = { none: top.hidden };
            """ + FreshReading + """
            show();
            out.live = top.hidden;
            console.log(JSON.stringify(out));
            """;
        Assert.Equal("""{"none":true,"live":false}""", RunScript(WholePage(Page(), test)));
    }

    [Fact]
    public void Render_NoReadingIn26Hours_GridChipNotDrawn()
    {
        string test = NoRecentReading + """
            longCache[720] = { at: now0, gap: 2700000, rows }; longCache[168] = { at: now0, gap: 900000, rows };
            show();
            const out = { none: $('gridChip').hidden };
            """ + FreshReading + """
            show();
            out.live = $('gridChip').hidden;
            console.log(JSON.stringify(out));
            """;
        Assert.Equal("""{"none":true,"live":false}""", RunScript(WholePage(Page(), test)));
    }

    [Fact]
    public void Render_RangeEndsWithNoRows_EnergyPerHourCardHidden()
    {
        // 30 days picked, the history ends 30 hours ago: none of the card's last 24 clock hours holds a row
        string test = NoRecentReading + """
            longCache[720] = { at: now0, gap: 2700000, rows }; longCache[168] = { at: now0, gap: 900000, rows };
            show();
            const card = $('hours').parentNode, out = { old: card.hidden };
            const fresh = rows.map((r) => ({ ...r, t: r.t + 30 * 3600000 - 60000 }));
            longCache[720] = { at: now0, gap: 2700000, rows: fresh }; longCache[168] = { at: now0, gap: 900000, rows: fresh };
            show();
            out.fresh = card.hidden;
            console.log(JSON.stringify(out));
            """;
        Assert.Equal("""{"old":true,"fresh":false}""", RunScript(WholePage(Page(), test)));
    }

    [Fact]
    public void Render_NoReadingIn26Hours_CutsTableListsTheStoredHistory()
    {
        // the history goes on battery at rows 0, 30, 60, 90 and 120: five cuts, the ones the 30-day card counts
        string test = NoRecentReading + """
            longCache[720] = { at: now0, gap: 2700000, rows }; longCache[168] = { at: now0, gap: 900000, rows };
            show();
            console.log(JSON.stringify({ none: html('cuts').includes(t('noneRecordedYet')), rows: (html('cuts').match(/<tr>/g) || []).length,
              card: html('battKpis').includes('<div class="v">5</div>') }));
            """;
        Assert.Equal("""{"none":false,"rows":5,"card":true}""", RunScript(WholePage(Page(), test)));
    }

    [Fact]
    public void Render_ThirtyDayCard_FilledFromTheHistoryAndHiddenWithNone()
    {
        string test = NoRecentReading + """
            longCache[720] = { at: now0, gap: 2700000, rows: [] }; longCache[168] = { at: now0, gap: 900000, rows: [] };
            show();
            const out = { none: { hidden: $('battCard').hidden } };
            longCache[720] = { at: now0, gap: 2700000, rows }; longCache[168] = { at: now0, gap: 900000, rows };
            show();
            out.rows = { hidden: $('battCard').hidden, kpis: html('battKpis') };
            console.log(JSON.stringify(out));
            """;
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), test)));
        var r = doc.RootElement;
        Assert.True(r.GetProperty("none").GetProperty("hidden").GetBoolean());   // no empty box
        Assert.False(r.GetProperty("rows").GetProperty("hidden").GetBoolean());
        Assert.Contains("class=\"kpi\"", r.GetProperty("rows").GetProperty("kpis").GetString(), StringComparison.Ordinal);
    }
}
