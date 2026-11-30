using System.Text.RegularExpressions;

namespace BluettiWatcher.Tests;

/// <summary>A refused change is said in the page's words with the limits and names the service's English gives; that English only behind a copy icon.</summary>
public sealed partial class PageI18nTests
{
    private const string CopyRaw = """
        const copied = []; var navigator = { clipboard: { writeText: (x) => { copied.push(x); return { then() {} }; } } };
        const copyAll = (root) => { walk(root, (x) => x.attrs['data-act'] === 'copy-details').forEach((b) => b.onclick()); return copied; };
        """;

    [GeneratedRegex(@"(?m)^  at_(\w+):")]
    private static partial Regex ActionTitleKey();

    [Fact]
    public void RefusedMode_EachField_SaysWhatItTakesFromItsOwnSchema()
    {
        var r = RunPanel(CopyRaw + """
            (async () => {
              mpEditMode('eco');
              mpDraft.mode.actions = [
                { typeId: 'test.all', enabled: true, enforce: false, settings: { mode: 'x', watts: 900, name: 'long', level: 5, inner: { depth: 0 }, services: ['s1', 'S1', 'a/b'] } },
                { typeId: 'test.plan', enabled: true, enforce: false, settings: {} }];
              answers = [{ status: 400, body: 'actions[0].settings.mode: not one of ["low","high"]; actions[0].settings.watts: over 300; actions[0].settings.level: under 10; actions[0].settings.name: longer than 20; '
                + 'actions[0].settings.inner.depth: under 1; actions[1].settings.plan: required; actions[0].settingsservice \'S1\' is listed twice; id: 1 to 32; actions: at most 32; flagWord: normal' }];
              await mpSaveMode();
              const ed = $('modesEdit'), out = {};
              for (const k of ['a0.mode', 'a0.watts', 'a0.level', 'a0.name', 'a0.inner.depth', 'a1.plan', 'a0', 'id', 'actions', 'flagWord']) out[k] = errOf(ed, k);
              console.log(JSON.stringify({ out, raw: copyAll(ed) }));
            })();
            """);
        Assert.Equal("""{"a0.mode":"errPick","a0.watts":"errRange{\"a\":0,\"b\":300}","a0.level":"errWhole{\"a\":10,\"b\":90}","a0.name":"errLen{\"a\":0,\"b\":20}","a0.inner.depth":"errMin{\"a\":1}","a1.plan":"modesNeedValue","a0":"errAction; errTwice{\"v\":\"S1\"}; errSlash{\"v\":\"a/b\"}","id":"errId","actions":"errItems{\"n\":32}","flagWord":"errPick"}""",
            r.GetProperty("out").GetRawText());
        string[] raw = [.. r.GetProperty("raw").EnumerateArray().Select(x => x.GetString()!)];
        Assert.Contains("over 300", raw);
        Assert.Contains("service 'S1' is listed twice", raw);
    }

    [Fact]
    public void RefusedRules_SayTheRangeInTheShownUnits()
    {
        var r = RunPanel(CopyRaw + """
            (async () => {
              mpRulesMore = true; mpPaintRules(); mpRulesDirty = true;
              mpRules[1].condition = { kind: 'socBelow', percent: 101, hysteresis: 2 };
              answers = [{ status: 400, body: 'rules[0].condition.seconds: 0 to 86400; rules[1].condition.percent: 0 to 100; rules: at most 32; rules[1].condition.kind: odd' }];
              await mpSaveRules();
              const box = $('modesRules');
              console.log(JSON.stringify([errOf(box, 'r0.seconds'), errOf(box, 'r1.percent'), errOf(box, 'rules'), errOf(box, 'r1.kind'), copyAll(box).length]));
            })();
            """);
        Assert.Equal("""["errRange{\"a\":0,\"b\":\"1440 uMin\"}","errRange{\"a\":0,\"b\":\"100 uPct\"}","errItems{\"n\":32}","errPick",4]""", r.GetRawText());
    }

    [Fact]
    public void RefusedWrite_SaysItsReasonAndCopiesTheServiceText()
    {
        var r = RunPanel(CopyRaw + """
            (async () => {
              const out = [];
              answers = [{ status: 404, body: 'no mode gone' }]; await mpSelect('quiet'); out.push(mpMsg.text, selError);
              answers = [{ status: 500, body: 'modes.json not saved: disk full' }]; await mpHibernate(false); out.push(mpMsg.text); copyAll($('setMsg'));
              mpView.settings.rules[0].modeId = 'quiet';
              answers = [{ status: 409, body: 'a rule chooses quiet' }]; await mpDeleteMode('quiet'); out.push(mpMsg.text); copyAll($('modesMsg'));
              mpNewMode(); mpDraft.mode.id = 'quiet'; mpDraft.mode.name = 'Quiet';
              answers = [{ status: 409, body: 'mode quiet exists' }]; await mpSaveMode(); out.push(mpDraft.msg);
              mpDraft.mode.id = 'other';
              answers = [{ status: 403, body: 'forbidden: x' }]; await mpSaveMode(); out.push(mpDraft.msg); copyAll($('modesEdit'));
              answers = [{ status: 500, body: 'rules not saved' }]; mpRulesDirty = true; await mpSaveRules(); out.push(mpRulesMsg); copyAll($('modesRules'));
              console.log(JSON.stringify([out, copied]));
            })();
            """);
        Assert.Equal("""[["modesGone","modesGone","modesNotStored","modesDelRule{\"n\":\"Quiet\"}","errIdTaken{\"v\":\"quiet\"}","modesNotSaved","modesNotStored"],["modes.json not saved: disk full","a rule chooses quiet","forbidden: x","rules not saved"]]""", r.GetRawText());
    }

    [Fact]
    public void UnavailableAction_NamesTheActionAndCopiesTheReason()
    {
        var r = RunPanel(CopyRaw + """
            mpEditMode('eco'); mpAddAction('test.off');
            const w = walk($('modesEdit'), (x) => x.className === 'warn')[0];
            console.log(JSON.stringify([w.textContent, copyAll(w)]));
            """);
        Assert.Equal("""["modesUnavailable{\"r\":\"Off here\"}",["no such device"]]""", r.GetRawText());
    }

    [Fact]
    public void Dictionary_EachActionTypeWithItsOwnCheckHasItsSentence()
    {
        string page = Page().Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] types = [.. ActionTitleKey().Matches(page).Select(m => m.Groups[1].Value).Where(x => !string.Equals(x, "windows_phoneLink", StringComparison.Ordinal))];   // Phone Link takes no settings
        Assert.Equal(24, types.Length);   // 12 in each language
        foreach (string type in types) Assert.Equal(2, Regex.Count(page, $"(?m)^  eh_{type}:", RegexOptions.NonBacktracking));
    }
}
