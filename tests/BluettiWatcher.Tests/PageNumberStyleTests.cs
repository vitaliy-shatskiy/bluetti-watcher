using System.Text.Json;
using System.Text.RegularExpressions;

namespace BluettiWatcher.Tests;

/// <summary>Numbers come from Intl.NumberFormat in the page's language, a percent is "15%" in both. Run in Jint over the whole page script.</summary>
public sealed partial class PageI18nTests
{
    // the browser's formatter as the page asks for it: the language's decimal mark, the digits, no grouping; built counts them
    private const string NumberFormatStub = """
        let built = 0;
        Intl.NumberFormat = function (l, o) { built++; this.format = (x) => { const s = Number(x).toFixed(o.maximumFractionDigits); return o.useGrouping === false ? (l === 'uk' ? s.replace('.', ',') : s) : 'grouped'; }; };
        fmt.cache = undefined;
        """;

    [GeneratedRegex(@"[\d}]\s%")]
    private static partial Regex SpacedPercent();

    [Fact]
    public void Fmt_EachLanguage_IsIntlsNumberWithoutGroupingBuiltOnce()
    {
        const string test = NumberFormatStub + """
            const out = [];
            for (const l of ['en', 'uk', 'en']) { lang = l; out.push(fmt(23181.54), fmt(50, 2), fmt(null)); }
            console.log(JSON.stringify([out, built]));
            """;
        Assert.Equal("""[["23181.5","50.00","–","23181,5","50,00","–","23181.5","50.00","–"],4]""", RunScript(WholePage(Page(), test)));
    }

    [Fact]
    public void Dictionary_PercentHasNoSpaceInEitherLanguage()
    {
        string page = Page().Replace("\r\n", "\n", StringComparison.Ordinal);
        var (start, _, end) = Blocks(page);
        Assert.Empty(DictEntry().Matches(page[start..end]).Where(m => SpacedPercent().IsMatch(m.Groups[2].Value)).Select(m => m.Groups[1].Value));
    }

    [Fact]
    public void Show_UkrainianPage_VoltsAndTheStationsValuesUseItsDecimalsAndUnits()
    {
        string test = NoRecentReading + NumberFormatStub + """
            lang = 'uk';
            lastRows = [{ at: new Date(now0 - 30000).toISOString(), soc: 40, outAc: 100, outDc: 0, inAc: 0, inDc: 0, mains: true, volt: 230.4, hz: 50.02 }];
            lastNow.last = { at: lastRows[0].at, station: { packVolt: 51.2, packAmp: 3.5, emptyGapHours: 0.4, tempAmbient: 24.5, minutesToEmpty: 30, minutesToFull: null } };
            show();
            console.log(JSON.stringify([html('rows'), html('stationBody')]));
            """;
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), test)));
        string rows = doc.RootElement[0].GetString()!, station = doc.RootElement[1].GetString()!;
        Assert.Contains("230,4 В", rows, StringComparison.Ordinal);
        Assert.Contains("50,02", rows, StringComparison.Ordinal);
        foreach (string s in new[] { "51,2 В", "3,5 А", "різниця 0,4 год", "24,5 °C" }) Assert.Contains(s, station, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\d\.\d", station);
    }
}
