using System.Globalization;
using System.Text.RegularExpressions;

namespace BluettiWatcher.Tests;

/// <summary>The energy-per-hour chart's unit label: clear of the bars, whichever hour is the tallest.</summary>
public sealed partial class PageI18nTests
{
    [GeneratedRegex(@"<text x=""([\d.]+)"" y=""([\d.]+)""[^>]*>Wh</text>")]
    private static partial Regex HoursUnit();

    [GeneratedRegex(@"<rect x=""([\d.]+)"" y=""([\d.]+)""")]
    private static partial Regex HoursBar();

    [Fact]
    public void Hours_TallestBarFirst_UnitLabelIsAboveEveryBar()
    {
        // four hours of readings, the first hour's load the highest
        string test = """
            const T = Date.now(); lastRows = [];
            for (let i = 300; i >= 1; i--) lastRows.push({ at: new Date(T - i * 60000).toISOString(), soc: 60, outAc: i > 150 ? 2000 : 100, outDc: 0, inAc: 0, inDc: 0, mains: true, volt: 230, hz: 50 });
            lastNow = { type: '', capacityWh: 2048, thresholds: { stopAt: 10, emergencyAt: 20, warnAt: 15, hibernateAt: 5 }, notes: [], note: '', dtekWatcher: { state: 'off', notes: [] } };
            show();
            console.log($('hours').innerHTML);
            """;
        string svg = RunScript(WholePage(Page(), test));
        double N(Match m, int group) => double.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture);
        var unit = HoursUnit().Match(svg);
        Assert.True(unit.Success, svg);
        var bars = HoursBar().Matches(svg);
        Assert.NotEmpty(bars);
        // 4 px under the baseline hold the letters that hang below it
        Assert.True(N(unit, 2) + 4 <= bars.Min(b => N(b, 2)), $"the unit's baseline {N(unit, 2)}, the tallest bar's top {bars.Min(b => N(b, 2))}");
    }
}
