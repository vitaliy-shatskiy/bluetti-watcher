using System.Text.Json;

namespace BluettiWatcher.Tests;

/// <summary>
/// The service's own words never stand on the page: a note it cannot word is a line in the page's language, the service's text
/// behind an icon that copies it. Run in Jint over the whole page script.
/// </summary>
public sealed partial class PageI18nTests
{
    // what a copy icon copies is caught; `icons` lists the icons an element is given
    private const string CopyCapture = """
        const copied = []; navigator.clipboard = { writeText: (x) => { copied.push(x); return { then() {} }; } };
        document.createElementNS = document.createElement;
        const icons = (el) => { const list = []; el.append = (b) => list.push(b); return list; };
        """;

    [Fact]
    public void NoteText_UnknownCodeOrNone_IsALineInThePagesLanguage()
    {
        const string test = """
            const out = [];
            for (const l of ['en', 'uk']) { lang = l; out.push(noteText({ code: 'brand-new', text: 'the service text' }), notesText([], 'the service text'), noteText({ code: 'brand-new', text: '' }), notesText([], '')); }
            console.log(JSON.stringify([out, I18N.en.noteUnknown, I18N.uk.noteUnknown]));
            """;
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), test)));
        string? en = doc.RootElement[1].GetString(), uk = doc.RootElement[2].GetString();
        Assert.NotEqual(en, uk);
        Assert.Equal([en, en, en, "", uk, uk, uk, ""], doc.RootElement[0].EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void Show_NoteThePageCannotWord_CopiesTheServiceTextBehindAnIcon()
    {
        string test = NoRecentReading + CopyCapture + """
            const chip = $('noteChip').lastChild, list = icons(chip);
            lastNow.notes = [{ code: 'brand-new', text: 'the service text', args: [] }, { code: 'max-held', text: 'Max held back', args: [] }];
            show();
            const out = { text: chip.textContent, want: `${t('noteUnknown')}; ${t('n_max_held')}`, icons: list.length };
            list[0].onclick(); out.copied = copied;
            lastNow.notes = [{ code: 'max-held', text: 'Max held back', args: [] }]; show();
            out.after = list.length;   // a note the page words itself has nothing to copy
            console.log(JSON.stringify(out));
            """;
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), test)));
        var r = doc.RootElement;
        Assert.Equal(r.GetProperty("want").GetString(), r.GetProperty("text").GetString());
        Assert.Equal("""[1,["the service text"],1]""", $"[{r.GetProperty("icons")},{r.GetProperty("copied").GetRawText()},{r.GetProperty("after")}]");
    }

    [Fact]
    public void MpSelect_ServiceDown_LineGoesAtTheNextAnswerAndARefusalStays()
    {
        var r = RunPanel("""
            (async () => {
              const real = fetch, said = () => [$('modeLine').textContent, $('modesMsg').hidden];
              fetch = () => Promise.reject(new TypeError('Failed to fetch'));
              await mpSelect('quiet');
              const out = { down: said() };
              await mpRefresh(); out.stillDown = said();
              fetch = real;
              await mpRefresh(); out.back = said();
              answers = [{ status: 404, body: 'no mode gone' }]; await mpSelect('quiet'); await mpRefresh(); out.refused = said();
              console.log(JSON.stringify(out));
            })();
            """);
        const string down = """["serviceDown{\"e\":\"Failed to fetch\"}",false]""";
        Assert.Equal(down, r.GetProperty("down").GetRawText());
        Assert.Equal(down, r.GetProperty("stillDown").GetRawText());
        Assert.Equal("""["modeAutoIs{\"m\":\"modeEco\"}",true]""", r.GetProperty("back").GetRawText());
        Assert.Equal("""["modesGone",false]""", r.GetProperty("refused").GetRawText());
    }

    [Fact]
    public void PressModeAndPlan_ServiceDown_LineGoesOnceTheServiceAnswersAgain()
    {
        string test = NoRecentReading + FreshReading + """
            document.body.classList = { toggle() {} };
            mpEngine = 'legacy'; mpView = null;
            Object.assign(lastNow, { modeError: '', modePending: null, powerMode: 'normal', powerPlan: { id: 'balanced', name: 'Balanced' } });
            let n = 0, down = () => true;
            fetch = (u) => (down(u) ? Promise.reject(new TypeError('Failed to fetch'))
              : Promise.resolve({ ok: true, status: 200, text: () => Promise.resolve(JSON.stringify({ ...lastNow, n: ++n })), json: () => Promise.resolve({ rows: [] }) }));
            const mk = (d) => ({ dataset: d, disabled: false, textContent: 'Eco', setAttribute() {}, removeAttribute() {} });
            const eco = mk({ m: 'eco' }), high = mk({ p: 'high' }), said = () => ($('modeLine').hidden ? '' : $('modeLine').textContent);
            const out = {};
            (async () => {
              await pressMode(eco, [eco]); await load(); out.mode = said();
              down = () => false; await load(); out.modeBack = said();
              down = () => true; await pressPlan(high, [high]); out.plan = said();
              down = () => false; await load(); out.planBack = said();
              // only the press got no answer: its failure is said, until the read after the one that followed the press
              down = (u) => u === '/api/mode'; await pressMode(eco, [eco]); out.blip = said();
              await load(); out.blipBack = said();
              console.log(JSON.stringify(out));
            })();
            """;
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), test)));
        var r = doc.RootElement;
        Assert.Equal("Eco: service not answering", r.GetProperty("mode").GetString());
        Assert.Equal("", r.GetProperty("modeBack").GetString());
        Assert.Equal("After eco «High» was not saved, the service is not answering", r.GetProperty("plan").GetString());
        Assert.Equal("", r.GetProperty("planBack").GetString());
        Assert.Equal("Eco: service not answering", r.GetProperty("blip").GetString());
        Assert.Equal("", r.GetProperty("blipBack").GetString());
    }

    [Fact]
    public void PressMode_RefusedWithoutACode_SaysSoInPageWordsAndKeepsTheReasonForTheIcon()
    {
        string page = Page();
        string script = $$"""
            var modeError = '', modeErrorCode = '', modeErrorDetail = '', modePress = null, planError = null, writeSeq = 0, lastNow = null;
            function fetch() { return Promise.resolve({ ok: false, status: 500, json: () => Promise.resolve({ message: 'disk full' }) }); }
            function load() { return Promise.resolve(); } async function settle() {}
            function t(k) { return k; } function noteText(n) { return 'note:' + n.code; } function paintMode() {}
            const all = [{ dataset: { m: 'eco' }, disabled: false, textContent: 'Eco' }];
            eval({{Js(FunctionText(page, "pressMode"))}});
            pressMode(all[0], all).then(() => console.log(JSON.stringify([modeError, modeErrorCode, modeErrorDetail])));
            """;
        Assert.Equal("""["note:mode-press-failed","mode-press-failed","disk full"]""", RunScript(script));
        var (en, uk) = Dictionaries(page.Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.True(en.Contains("n_mode_press_failed") && uk.Contains("n_mode_press_failed"));
    }

    [Fact]
    public void PaintMode_FailedChoice_TheLineHoldsNoServiceTextAndItsIconCopiesIt()
    {
        string test = CopyCapture + """
            const line = $('modeLine'), list = icons(line), out = [];
            const D = { modePending: null, powerMode: 'normal', powerPlan: { id: 'balanced', name: 'Balanced' } };
            // the press's own failure, then the service's saved ones: coded with its reason, and with no code
            modeError = noteText({ code: 'mode-press-failed' }); modeErrorCode = 'mode-press-failed'; modeErrorDetail = 'disk full';
            paintMode({ ...D, modeError: '' }); out.push(line.textContent);
            modeError = modeErrorCode = modeErrorDetail = '';
            paintMode({ ...D, modeError: 'Eco: exit 1: boom', modeErrorNote: { code: 'mode-failed', text: 'Eco: exit 1: boom', args: ['Eco', 'exit 1: boom'] } }); out.push(line.textContent);
            paintMode({ ...D, modeError: 'anything else', modeErrorNote: { code: 'mode-other', text: 'anything else', args: ['anything else'] } }); out.push(line.textContent);
            paintMode({ ...D, modeError: 'Max held back', modeErrorNote: { code: 'max-held', text: 'Max held back', args: [] } });
            list.forEach((b) => b.onclick());
            console.log(JSON.stringify({ out, copied, icons: list.length }));
            """;
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), test)));
        var r = doc.RootElement;
        Assert.All(r.GetProperty("out").EnumerateArray(), e => Assert.DoesNotMatch("disk full|exit 1|anything else|\\{\\d", e.GetString()));
        Assert.Equal("""["disk full","Eco: exit 1: boom","anything else"]""", r.GetProperty("copied").GetRawText());   // a refusal the page words has no icon
    }

    // the codes whose English text ends in the service's own reason
    [Theory]
    [InlineData("mode-failed", "Eco|exit 1: boom", "exit 1: boom")]
    [InlineData("mode-other", "anything else", "anything else")]
    [InlineData("mode-dropped", "Max|something new", "something new")]
    [InlineData("reading-rejected", "12:34|out of range", "out of range")]
    [InlineData("wake-disarm-failed", "0x80070005", "0x80070005")]
    [InlineData("dtek-dataset-failed", "network|: HTTP 502", "HTTP 502")]
    [InlineData("dtek-site-failed", "format|: no table", "no table")]
    public void NoteText_CodeWithAServiceReason_LeavesTheReasonToTheIcon(string code, string args, string reason)
    {
        ArgumentNullException.ThrowIfNull(args);
        string test = $$"""
            const n = { code: {{Js(code)}}, text: 'the whole text', args: {{JsonSerializer.Serialize(args.Split('|'))}} }, out = [];
            for (const l of ['en', 'uk']) { lang = l; out.push(noteText(n)); }
            console.log(JSON.stringify([out, noteDetails([n])]));
            """;
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), test)));
        Assert.All(doc.RootElement[0].EnumerateArray(), e => Assert.DoesNotContain(reason, e.GetString()!, StringComparison.Ordinal));
        Assert.Equal("the whole text", doc.RootElement[1].GetString());
    }
}
