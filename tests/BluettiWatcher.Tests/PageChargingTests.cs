using System.Text.Json;

namespace BluettiWatcher.Tests;

/// <summary>On mains the page says "charging" only while the battery takes power: an input that equals the load only passes through.</summary>
public sealed partial class PageI18nTests
{
    [Theory]
    [InlineData(100, 311, 311, false)]
    [InlineData(99, 447, 447, false)]   // the station holds 99 % too
    [InlineData(99, 320, 311, false)]   // a difference of 10 W is measuring noise
    [InlineData(40, 0, 100, false)]
    [InlineData(62, 2047, 90, true)]
    [InlineData(100, 400, 311, true)]
    [InlineData(40, 300, 400, true)]   // a station that counts only the charging power as its input
    public void Render_OnMains_SaysChargingOnlyWhileTheBatteryTakesPower(int soc, int input, int load, bool charging)
    {
        string test = NoRecentReading + $$"""
            longCache[720] = { at: now0, gap: 2700000, rows }; longCache[168] = { at: now0, gap: 900000, rows };
            lastRows = [{ at: new Date(now0 - 30000).toISOString(), soc: {{soc}}, outAc: {{load}}, outDc: 0, inAc: {{input}}, inDc: 0, mains: true, volt: 230, hz: 50 }];
            const flags = {}; $('ring').classList = { toggle: (c, on) => { flags[c] = on; } };
            show();
            console.log(JSON.stringify({ ring: flags.charging, chip: $('gridChip').lastChild.textContent, wantChip: {{(charging ? "true" : "false")}} ? t('gridCharging', { w: uW({{input}}) }) : t('gridOn'),
              trend: $('trend').textContent, left: $('left').textContent, reach: html('reach'), want: t({{(charging ? "'charging'" : "'onMains'")}}) }));
            """;
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), test)));
        var r = doc.RootElement;
        string want = r.GetProperty("want").GetString()!;   // t() always gives a string
        Assert.Equal(charging, r.GetProperty("ring").GetBoolean());
        Assert.Equal(r.GetProperty("wantChip").GetString(), r.GetProperty("chip").GetString());
        Assert.Equal(want, r.GetProperty("trend").GetString());
        Assert.Equal(want, r.GetProperty("left").GetString());
        Assert.Contains($">{want}<", r.GetProperty("reach").GetString(), StringComparison.Ordinal);
    }
}
