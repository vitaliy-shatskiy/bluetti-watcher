namespace BluettiWatcher.Tests;

/// <summary>
/// The Auto rules while the page repaints them: the control the keyboard is in keeps it, with its caret and the text as typed,
/// and an edit not saved yet stays. Run over <see cref="FocusDom"/>.
/// </summary>
public sealed partial class PageI18nTests
{
    private const string RulesDom = FocusDom + """
        const TIMES = view({});
        TIMES.settings.rules = [{ condition: { kind: 'timeWindow', from: '23:00', to: '07:00' }, modeId: 'eco' }, { condition: { kind: 'socBelow', percent: 20, hysteresis: 2 }, modeId: 'normal' }];
        const at = (f) => { const c = F($('modesRules'), f); c.focus(); return c; };
        const write = (f, text, caret) => { const c = at(f); c.value = text; c.oninput(); c.setSelectionRange(caret, caret); };
        const now = () => { const c = document.activeElement; return c && $('modesRules').contains(c) ? [c.attrs['data-f'] || c.attrs['data-act'], c.value, c.selectionStart ?? null] : null; };
        const poll = async (v) => { answers = [{ status: 200, body: v }]; await mpRefresh(); };
        const saveOn = () => !A($('modesRules'), 'save-rules').disabled;
        """;

    [Theory]
    [InlineData("write('r0.seconds', '12', 1)", """[["r0.seconds","12",1],true]""")]
    [InlineData("write('r0.seconds', '1,', 2)", """[["r0.seconds","1,",2],true]""")]   // half a number, as typed
    [InlineData("write('r0.seconds', '', 0)", """[["r0.seconds","",0],true]""")]
    [InlineData("at('r0.seconds').setSelectionRange(1, 1)", """[["r0.seconds","3",1],false]""")]   // in it, nothing typed
    public void RulesSentence_MinutePollOnAField_ItKeepsKeyboardCaretAndText(string act, string expected)
    {
        var r = RunPanel(RulesDom + "(async () => { " + act + "; await poll(view({})); console.log(JSON.stringify([now(), saveOn()])); })();");
        Assert.Equal(expected, r.GetRawText());
    }

    [Theory]
    [InlineData("write('r0.from', '22:3', 2)", """["r0.from","22:3",2]""")]
    [InlineData("write('r1.percent', '15.', 3)", """["r1.percent","15.",3]""")]
    [InlineData("at('r1.kind')", """["r1.kind","socBelow",null]""")]
    [InlineData("{ const c = at('r0.modeId'); c.value = 'quiet'; c.onchange(); }", """["r0.modeId","quiet",null]""")]
    public void RulesList_MinutePollOnAField_ItKeepsKeyboardCaretAndText(string act, string expected)
    {
        var r = RunPanel(RulesDom + "(async () => { mpView = TIMES; mpPaintRules(); " + act + "; await poll(TIMES); console.log(JSON.stringify(now())); })();");
        Assert.Equal(expected, r.GetRawText());
    }

    [Theory]
    [InlineData("modesLess")]
    [InlineData("modesMoreN")]
    public void RulesStepper_MinutePollAfterAStep_TheButtonKeepsTheKeyboardAndTheStepStays(string button)
    {
        var r = RunPanel(RulesDom + "const which = '" + button + "';" + """
            (async () => {
              const step = walk($('modesRules'), (x) => x.attrs['aria-label'] === which)[1];   // the second rule's
              step.focus(); step.onclick();
              await poll(view({}));
              const c = document.activeElement;
              console.log(JSON.stringify([!!c && c === walk($('modesRules'), (x) => x.attrs['aria-label'] === which)[1], F($('modesRules'), 'r1.seconds').value]));
            })();
            """);
        Assert.Equal(string.Equals(button, "modesLess", StringComparison.Ordinal) ? """[true,"2"]""" : """[true,"4"]""", r.GetRawText());
    }

    [Fact]
    public void Rules_FieldFocusedNothingTyped_ShowsTheRulesSavedElsewhere()
    {
        var r = RunPanel(RulesDom + """
            (async () => {
              at('r0.seconds');
              const v = view({}); v.settings.rules[0].condition.seconds = 600;
              await poll(v);
              console.log(JSON.stringify(now()));
            })();
            """);
        Assert.Equal("""["r0.seconds","10",null]""", r.GetRawText());
    }

    [Fact]
    public void Rules_ModesDeleteAnswersWhileTyping_TheFieldKeepsKeyboardCaretAndText()
    {
        var r = RunPanel(RulesDom + """
            (async () => {
              const v = view({}); v.settings.modes = v.settings.modes.filter((m) => m.id !== 'quiet');
              answers = [{ status: 200, body: v }];
              const p = mpDeleteMode('quiet');
              write('r0.seconds', '1,', 1);   // typed while the press is out
              await p;
              console.log(JSON.stringify([now(), saveOn()]));
            })();
            """);
        Assert.Equal("""[["r0.seconds","1,",1],true]""", r.GetRawText());
    }

    [Fact]
    public void Rules_SaveRefusedWhileTyping_TheFieldKeepsKeyboardCaretAndText()
    {
        var r = RunPanel(RulesDom + """
            (async () => {
              write('r0.seconds', '12', 2);
              answers = [{ status: 400, body: 'rules[1].modeId: no mode normal' }];
              const p = mpSaveRules();
              write('r1.seconds', '4,', 1);
              await p;
              console.log(JSON.stringify([now(), saveOn(), F($('modesRules'), 'r0.seconds').value, mpRulesMsg]));
            })();
            """);
        Assert.Equal("""[["r1.seconds","4,",1],true,"12","modesFix"]""", r.GetRawText());
    }

    [Fact]
    public void Rules_SaveRefusedWithTheKeyboardOnSave_SaveKeepsIt()
    {
        var r = RunPanel(RulesDom + """
            (async () => {
              write('r0.seconds', '12', 2);
              answers = [{ status: 500, body: 'not stored' }];
              const b = A($('modesRules'), 'save-rules'); b.focus();
              await b.onclick(); await null;
              console.log(JSON.stringify(now()));
            })();
            """);
        Assert.Equal("""["save-rules","",null]""", r.GetRawText());
    }

    [Fact]
    public void Rules_SaveRefusedOnThePageWithTheKeyboardOnSave_SaveKeepsIt()
    {
        var r = RunPanel(RulesDom + """
            (async () => {
              write('r0.seconds', '', 0);
              const b = A($('modesRules'), 'save-rules'); b.focus();
              await b.onclick(); await null;
              console.log(JSON.stringify([now(), fetches.length]));
            })();
            """);
        Assert.Equal("""[["save-rules","",null],0]""", r.GetRawText());
    }

    [Fact]
    public void Rules_EditMadeWhileTheSaveIsOut_StaysToBeSaved()
    {
        var r = RunPanel(RulesDom + """
            (async () => {
              write('r0.seconds', '12', 2);
              const v = view({}); v.settings.rules[0].condition.seconds = 720;
              answers = [{ status: 200, body: v }];
              const p = mpSaveRules();
              write('r1.seconds', '45', 1);
              await p;
              const typed = [now(), saveOn()];
              v.settings.rules[1].condition.seconds = 2700;
              answers = [{ status: 200, body: v }];
              await mpSaveRules();
              console.log(JSON.stringify([typed, JSON.parse(fetches[1].body).map((x) => x.condition.seconds), saveOn()]));
            })();
            """);
        Assert.Equal("""[[["r1.seconds","45",1],true],[720,2700],false]""", r.GetRawText());
    }
}
