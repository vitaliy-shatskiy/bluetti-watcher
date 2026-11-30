namespace BluettiWatcher.Tests;

/// <summary>
/// Plain words: no config key, internal name or admin jargon in the page's dictionaries, chips that name a state rather than
/// "label: value", counts with the language's plural.
/// </summary>
public sealed partial class PageI18nTests
{
    [Theory]
    [InlineData("dtekWatcher.")]
    [InlineData("DTEK Watcher")]
    [InlineData("admin broker")]
    [InlineData("адмін-брокер")]
    [InlineData("elevated PowerShell")]
    [InlineData("PowerShell від імені адміністратора")]
    [InlineData("service log")]
    [InlineData("журнал сервісу")]
    [InlineData("config file")]
    [InlineData("файлу налаштувань")]
    [InlineData("hysteresis")]
    [InlineData("гістерезис")]
    [InlineData("Power-mode flag")]
    [InlineData("keep enforced")]
    [InlineData("see the log")]
    public void Dictionary_HoldsNoConfigKeyOrJargon(string word)
    {
        string page = Page().Replace("\r\n", "\n", StringComparison.Ordinal);
        var (start, _, end) = Blocks(page);
        var hits = DictEntry().Matches(page[start..end]).Where(m => m.Groups[2].Value.Contains(word, StringComparison.Ordinal)).Select(m => m.Groups[1].Value).ToList();
        Assert.Empty(hits);
    }

    [Fact]
    public void Dictionary_OutageCardTitle_NamesTheScheduleInThePageLanguage()
    {
        const string test = """console.log(JSON.stringify([I18N.en.dtekTitle, I18N.uk.dtekTitle]));""";
        Assert.Equal("""["Outage schedule","Графік відключень"]""", RunScript(WholePage(Page(), test)));
    }

    [Fact]
    public void PaintCloud_ChipNamesTheStateNeverLabelColonValue()
    {
        string page = Page();
        string script = $$"""
            const els = {}; function $(id) { return els[id] || (els[id] = { hidden: false, disabled: false, title: '', textContent: '', className: '', lastChild: {}, removeAttribute() {} }); }
            var document = { querySelectorAll: () => [] };
            function t(k, p) { return p ? k + JSON.stringify(p) : k; } function val(s) { return 'v_' + s; }
            let cloudNow, cloudErr = '', cloudBusy = false, cloudUrl = '';
            var srcList = null;
            function setupPaint() {}
            {{Const(page, "CLOUD_CHIP")}}
            {{Const(page, "CLOUD_TIP")}}
            eval({{Js(FunctionText(page, "cloudDate"))}});
            eval({{Js(FunctionText(page, "paintCloud"))}});
            const out = [];
            for (const state of ['ok', 'signed-out', 'sign-in-needed', 'error', 'off']) {
              cloudNow = { readingSource: 'auto', readingSourceFrom: 'default', cloud: { state, until: null }, signIn: { state: 'idle', message: '' } };
              paintCloud();
              out.push(els.cloudChip.lastChild.textContent);
            }
            console.log(JSON.stringify(out));
            """;
        Assert.Equal("""["cloudChip_ok","cloudChip_signed_out","cloudChip_sign_in_needed","cloudChip_error","cloudChip_off"]""", RunScript(script));
        var (en, uk) = Dictionaries(page.Replace("\r\n", "\n", StringComparison.Ordinal));
        foreach (string k in new[] { "cloudChip_ok", "cloudChip_signed_out", "cloudChip_sign_in_needed", "cloudChip_error", "cloudChip_off" })
            Assert.True(en.Contains(k) && uk.Contains(k), k);
    }

    [Fact]
    public void Plural_ReadingsCount_TakesTheLanguagesForm()
    {
        const string test = """
            // Jint's PluralRules knows no Ukrainian 'many'; the browser's does
            Intl.PluralRules = function (l) { this.select = (n) => (l === 'en' ? (n === 1 ? 'one' : 'other') : n % 10 === 1 && n % 100 !== 11 ? 'one' : n % 10 >= 2 && n % 10 <= 4 && (n % 100 < 12 || n % 100 > 14) ? 'few' : 'many'); };
            const out = [];
            for (const l of ['en', 'uk']) { lang = l; for (const n of [1, 2, 5, 21, 1352]) out.push(plural('readings', n)); }
            console.log(JSON.stringify(out));
            """;
        Assert.Equal("""["1 reading","2 readings","5 readings","21 readings","1352 readings","1 показання","2 показання","5 показань","21 показання","1352 показання"]""",
            RunScript(WholePage(Page(), test)));
    }

    [Fact]
    public void RuleField_AriaLabel_StartsWithAWordNotAComma()
    {
        // the visible fragment follows the mode's name (", when the power is out longer than"); its field's name starts with the word
        Assert.Contains("t(off ? 'autoWhenOff' : 'autoWhenOn').replace(/^,\\s*/, '')", Page(), StringComparison.Ordinal);
    }
}
