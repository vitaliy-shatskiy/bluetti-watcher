using System.Text.Json;

namespace BluettiWatcher.Tests;

/// <summary>The time-left tile and the level rows on battery: the end's day (tomorrow, or its date further on), whole minutes.</summary>
public sealed partial class PageI18nTests
{
    private static JsonElement TimeLeft(double hoursLeft) => JsonElement.Parse(RunScript(WholePage(Page(), NoRecentReading + $$"""
        longCache[720] = { at: now0, gap: 2700000, rows }; longCache[168] = { at: now0, gap: 900000, rows };
        lastRows = [{ at: new Date(now0 - 30000).toISOString(), soc: 80, outAc: 100, outDc: 0, inAc: 0, inDc: 0, mains: false, volt: 230, hz: 50 }];
        lastNow.hoursLeft = {{hoursLeft.ToString(System.Globalization.CultureInfo.InvariantCulture)}};
        show();
        const at = (h) => dmy(Date.now() + h * 3600000);
        console.log(JSON.stringify({ left: html('left'), sub: $('leftSub').textContent, reach: html('reach'), tomorrow: t('tomorrow'),
          end: at({{hoursLeft.ToString(System.Globalization.CultureInfo.InvariantCulture)}}), levels: [at(72), at(84), at(90)] }));
        """)));

    [Fact]
    public void Render_EndFourDaysAway_TileAndLevelRowsCarryTheDateNotTomorrow()
    {
        // 80 % over 96 h: 20 % at 72 h, 10 % at 84 h, 5 % at 90 h, every one a later day
        var r = TimeLeft(96);
        string sub = r.GetProperty("sub").GetString()!, reach = r.GetProperty("reach").GetString()!;
        Assert.DoesNotContain(r.GetProperty("tomorrow").GetString()!, sub, StringComparison.Ordinal);
        Assert.Contains(r.GetProperty("end").GetString()!, sub, StringComparison.Ordinal);
        foreach (var d in r.GetProperty("levels").EnumerateArray()) Assert.Contains(d.GetString()!, reach, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_EndNextDay_TileSaysTomorrow()
    {
        var r = TimeLeft(24);
        string sub = r.GetProperty("sub").GetString()!;
        Assert.EndsWith(" " + r.GetProperty("tomorrow").GetString()!, sub, StringComparison.Ordinal);
        Assert.DoesNotContain(r.GetProperty("end").GetString()!, sub, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_HoursLeftJustUnderTwo_TileRoundsToTwoHoursNotSixtyMinutes()
    {
        string left = TimeLeft(1.995).GetProperty("left").GetString()!;
        Assert.StartsWith("2<small>", left, StringComparison.Ordinal);
        Assert.Contains(" 00<small>", left, StringComparison.Ordinal);
    }
}
