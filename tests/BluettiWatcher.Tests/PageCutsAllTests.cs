namespace BluettiWatcher.Tests;

/// <summary>"Show all" in the power cuts table: the older cuts from the stored history, the recent ones from the 26 h of readings.</summary>
public sealed partial class PageI18nTests
{
    // the last hour of readings, on battery for the last half hour (a live cut); three days of 15-minute averages: a cut on
    // each day, the last one 14 h ago, and the live cut at the end
    private const string LiveCutAndOlder = """
        const T = Date.now();
        lastRows = [];
        for (let i = 60; i >= 1; i--) lastRows.push({ at: new Date(T - i * 60000).toISOString(), soc: 50, outAc: 100, outDc: 0, inAc: 0, inDc: 0, mains: i > 30, volt: 230, hz: 50 });
        const hist = [], N = 288;
        for (let i = 0; i <= N; i++) hist.push({ t: T - (N - i) * 900000, soc: 50, load: 100, inp: 0, mains: i % 96 !== 40 && i < N - 2, volt: 230, hz: 50 });
        longCache[720] = { at: T, gap: 2700000, rows: hist }; longCache[168] = { at: T, gap: 900000, rows: hist };
        lastNow = { type: '', capacityWh: 2048, thresholds: { stopAt: 10, emergencyAt: 20, warnAt: 15, hibernateAt: 5 }, notes: [], note: '', dtekWatcher: { state: 'off', notes: [] } };
        """;

    [Fact]
    public void CutsTable_ShowAllDuringALiveCut_TheLiveCutStaysLiveAndEveryOlderCutIsThere()
    {
        string test = LiveCutAndOlder + """
            cutsOpen = true;
            show();
            const h = $('cuts').innerHTML;
            console.log(JSON.stringify({ rows: h.split('<tr>').length - 1, now: h.includes(t('cutNow')), lost: h.includes(t('cutLost')) }));
            """;
        Assert.Equal("""{"rows":4,"now":true,"lost":false}""", RunScript(WholePage(Page(), test)));
    }

    [Fact]
    public void CutsTable_ShowAllButton_CountsTheRowsItOpens()
    {
        string test = LiveCutAndOlder + """
            show();
            const named = $('cuts').innerHTML.includes(t('cutsAll', { n: 4 }));
            cutsOpen = true;
            show();
            console.log(JSON.stringify({ named, left: $('cuts').innerHTML.includes('data-cuts') }));
            """;
        Assert.Equal("""{"named":true,"left":false}""", RunScript(WholePage(Page(), test)));
    }
}
