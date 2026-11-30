namespace BluettiWatcher.Tests;

/// <summary>The charge in energy under the ring: the stored energy and the capacity in one unit.</summary>
public sealed partial class PageI18nTests
{
    [Fact]
    public void Ring_LargeCapacity_EnergyAndCapacityInOneUnit()
    {
        string test = """
            lastRows = [{ at: new Date(Date.now() - 30000).toISOString(), soc: 40, outAc: 100, outDc: 0, inAc: 0, inDc: 0, mains: true, volt: 230, hz: 50 }];
            lastNow = { type: 'AC500', capacityWh: 18432, thresholds: { stopAt: 10, emergencyAt: 20, warnAt: 15, hibernateAt: 5 }, notes: [], note: '', dtekWatcher: { state: 'off', notes: [] } };
            show();
            const big = $('wh').textContent;
            lastNow.capacityWh = 2048; show();
            console.log(JSON.stringify([big, $('wh').textContent]));
            """;
        Assert.Equal("""["about 7.4 of 18.4 kWh","about 819 of 2048 Wh"]""", RunScript(WholePage(Page(), test)));
    }
}
