using System.Text.Json;

namespace BluettiWatcher.Tests;

/// <summary>The one load card: the range's load and what switches on above the idle load, each figure once, in plain rows. Run in Jint over the whole page script.</summary>
public sealed partial class PageI18nTests
{
    // 30 hours of readings a minute apart ending a minute ago: 119 W idle, 206 W for 11 minutes of every hour
    private const string LoadHistory = NoRecentReading + """
        Intl.PluralRules = function (l) { this.select = (n) => (l === 'en' ? (n === 1 ? 'one' : 'other') : n % 10 === 1 && n % 100 !== 11 ? 'one' : n % 10 >= 2 && n % 10 <= 4 && (n % 100 < 12 || n % 100 > 14) ? 'few' : 'many'); };
        const minutes = []; for (let m = 0; m < 1800; m++) minutes.push({ t: now0 - 60000 - (1799 - m) * 60000, soc: 60, load: m % 60 < 11 ? 206 : 119, inp: 0, mains: true, volt: 230, hz: 50 });
        const put = (list) => { longCache[720] = { at: now0, gap: 600000, rows: list }; longCache[168] = { at: now0, gap: 600000, rows: list }; show(); };
        const texts = () => [...html('loadStats').matchAll(/<(?:span|div)[^>]*>([^<>]+)</g)].map((m) => m[1]);
        """;

    [Fact]
    public void LoadCard_SaysEachFigureOnceInPlainRows()
    {
        string test = LoadHistory + """
            put(minutes);
            const en = texts(); lang = 'uk'; show();
            console.log(JSON.stringify([en, texts()]));
            """;
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), test)));
        string[] en = [.. doc.RootElement[0].EnumerateArray().Select(e => e.GetString()!)], uk = [.. doc.RootElement[1].EnumerateArray().Select(e => e.GetString()!)];
        foreach (string row in new[] { "Idle load", "119 W", "Peak", "206 W", "Average", "135 W", "Switched on 30 times", "Usually for 10 min", "Adds about 87 W", "On 17% of the time" })
            Assert.Single(en, row);
        foreach (string row in new[] { "Постійне", "119 Вт", "Вмикалося 30 разів", "Зазвичай на 10 хв", "Додає близько 87 Вт", "Працювало 17% часу" })
            Assert.Single(uk, row);
        // the idle load is the typical one here: the same figure is not said twice under two names
        Assert.DoesNotContain("Typical", en);
        Assert.DoesNotContain(en, s => s.Contains("up to", StringComparison.Ordinal));   // the peak less the idle load is no figure of its own
    }

    [Fact]
    public void LoadCard_NothingSwitchedOn_SaysSoOnce()
    {
        string test = LoadHistory + """
            put(minutes.map((r) => ({ ...r, load: 119 })));
            console.log(JSON.stringify(texts()));
            """;
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), test)));
        string[] en = [.. doc.RootElement.EnumerateArray().Select(e => e.GetString()!)];
        Assert.Single(en, "Nothing switched on");
        Assert.DoesNotContain(en, s => s.StartsWith("Usually", StringComparison.Ordinal) || s.StartsWith("Adds", StringComparison.Ordinal) || string.Equals(s, "–", StringComparison.Ordinal));
    }

    [Fact]
    public void LoadCard_NoReadingInTheRange_ClaimsNoLoad()
    {
        string test = LoadHistory + """
            localStorage.getItem = () => '1';
            put(minutes);
            console.log(JSON.stringify(texts()));
            """;
        Assert.Equal("""["no data"]""", RunScript(WholePage(Page(), test)));
    }

    [Fact]
    public void LoadCard_EnergyCardHidden_NoHalfRowIsLeft()
    {
        // one grid holds the three cards: the table spans it, or takes the hidden energy card's place beside the load card
        string main = MainMarkup();
        int two = main.IndexOf("<div class=\"two\">", StringComparison.Ordinal);
        Assert.True(two >= 0 && main.IndexOf("<div class=\"two\">", two + 1, StringComparison.Ordinal) < 0, "one .two grid");
        Assert.Contains("<div class=\"card wide\"><h2 data-i18n=\"powerCuts\"></h2>", main, StringComparison.Ordinal);
        string page = Page();
        Assert.Contains(".two>.wide{grid-column:1/-1}.two:has(>[hidden])>.wide{grid-column:auto}", page, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\.two\{[^}]*align-items:start", page);
        Assert.DoesNotContain(".two:has(>[hidden])>:not([hidden])", page, StringComparison.Ordinal);
    }
}
