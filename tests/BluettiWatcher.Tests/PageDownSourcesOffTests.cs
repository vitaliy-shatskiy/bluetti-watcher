namespace BluettiWatcher.Tests;

/// <summary>Every source switched off and the service not answering: the header still says since when it does not answer.</summary>
public sealed partial class PageI18nTests
{
    [Fact]
    public void Header_SourcesOffAndServiceDown_ServiceDownChipStays()
    {
        string test = """
            lastRows = [{ at: new Date(Date.now() - 30000).toISOString(), soc: 40, outAc: 100, outDc: 0, inAc: 0, inDc: 0, mains: true, volt: 230, hz: 50 }];
            lastNow = { type: 'AC200PL', capacityWh: 2048, thresholds: { stopAt: 10, emergencyAt: 20, warnAt: 15, hibernateAt: 5 }, notes: [], note: '', dtekWatcher: { state: 'off', notes: [] } };
            srcHealth = { sources: 'off' };
            downSince = Date.parse('2026-11-30T09:05:00+02:00');
            show();
            const s = $('staleChip'), out = { hidden: s.hidden, text: s.lastChild.textContent };
            downSince = 0; show();
            out.answers = s.hidden;   // the service answers again: no chip counts up with the sources off
            console.log(JSON.stringify(out));
            """;
        Assert.Equal("""{"hidden":false,"text":"Service not answering since 09:05","answers":true}""", RunScript(WholePage(Page(), test), "Europe/Kyiv"));
    }
}
