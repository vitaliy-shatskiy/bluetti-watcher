namespace BluettiWatcher.Tests;

/// <summary>
/// The open mode editor while the page repaints around it: the field being typed in keeps the keyboard, its caret and its text.
/// Run in Jint over the panel's own block, over a DOM that takes the focus from a node taken out of its parent, as a browser does.
/// </summary>
public sealed partial class PageI18nTests
{
    private const string FocusDom = """
        document.activeElement = null;
        let taken = 0;   // how often the focused node was taken out of the page
        const inside = (e, x) => walk(e, (n) => n === x).length > 0;
        function detach(x) {
          const p = x.parentNode;
          if (!p) return;
          if (document.activeElement && inside(x, document.activeElement)) { document.activeElement.selectionStart = document.activeElement.selectionEnd = 0; document.activeElement = null; taken++; }
          p.children.splice(p.children.indexOf(x), 1); x.parentNode = null;
        }
        function put(p, at, nodes) {
          for (const n of nodes) { const x = typeof n === 'object' ? n : { text: String(n) }; detach(x); if (at === null) p.children.push(x); else p.children.splice(at++, 0, x); x.parentNode = p; }
        }
        El.prototype.append = function (...n) { put(this, null, n); };
        El.prototype.replaceChildren = function (...n) { for (const x of [...this.children]) detach(x); put(this, null, n); };
        El.prototype.remove = function () { detach(this); };
        El.prototype.before = function (...n) { for (const x of n) put(this.parentNode, this.parentNode.children.indexOf(this), [x]); };
        El.prototype.after = function (...n) { put(this.parentNode, this.parentNode.children.indexOf(this) + 1, n); };
        El.prototype.contains = function (x) { return inside(this, x); };
        El.prototype.closest = function () { let e = this; while (e && !e.id) e = e.parentNode; return e || null; };
        El.prototype.querySelectorAll = function (sel) { const m = /\[([\w-]+)(?:="([^"]*)")?\]/.exec(sel); return walk(this, (e) => m[1] in e.attrs && (m[2] === undefined || e.attrs[m[1]] === m[2])); };
        El.prototype.focus = function () { document.activeElement = this; };
        El.prototype.setSelectionRange = function (a, b) { this.selectionStart = a; this.selectionEnd = b; };
        Object.defineProperty(El.prototype, 'childNodes', { get() { return this.children; } });
        Object.defineProperty(El.prototype, 'isConnected', { get() { let e = this; while (e.parentNode) e = e.parentNode; return Object.values(__ids).includes(e); } });
        // as in the markup: the editor waits beside the list
        for (const id of ['modesCard', 'modesList', 'modesEdit', 'modesRules']) $(id).id = id;
        $('modesCard').append($('modesList'), $('modesEdit'), $('modesRules'));
        mpPaintAll();
        let field;
        const type = (text, at) => { field = F($('modesEdit'), 'name'); field.focus(); field.value = text; field.oninput(); field.setSelectionRange(at, at); };
        const said = () => { const f = document.activeElement; return { taken, same: f === field, name: f && f.attrs['data-f'], text: f && f.value, caret: f && [f.selectionStart, f.selectionEnd], draft: mpDraft && mpDraft.mode.name }; };
        const view = (o) => ({ ...JSON.parse(JSON.stringify(VIEW)), ...o });
        const active = () => walk($('modesList'), (x) => x.className === 'mode' && walk(x, (y) => y.className === 'act').length > 0).map((x) => x.attrs['data-mode']).join();
        """;

    private const string Kept = """{"taken":0,"same":true,"name":"name","text":"Eco at night","caret":[5,5],"draft":"Eco at night"}""";

    [Fact]
    public void Editor_MinutePollWhileTyping_TheFieldKeepsKeyboardCaretAndText()
    {
        var r = RunPanel(FocusDom + """
            (async () => {
              mpEditMode('eco'); type('Eco at night', 5);
              answers = [{ status: 200, body: view({ activeModeId: 'normal' }) }];
              await mpRefresh();
              const block = walk($('modesList'), (x) => x.attrs['data-mode'] === 'eco')[0];
              console.log(JSON.stringify([said(), active(), $('modesList').children.map((x) => x.attrs['data-mode'] || x.tagName).join(), block.children.map((x) => x.id || x.className).join()]));
            })();
            """);
        Assert.Equal("[" + Kept + ""","normal","H3,normal,eco,quiet,DIV","mh,modesEdit"]""", r.GetRawText());
    }

    [Fact]
    public void NewModeEditor_MinutePollWhileTyping_TheFieldKeepsKeyboardCaretAndText()
    {
        var r = RunPanel(FocusDom + """
            (async () => {
              mpNewMode(); type('Eco at night', 5);
              answers = [{ status: 200, body: view({ activeModeId: 'normal' }) }];
              await mpRefresh();
              console.log(JSON.stringify([said(), active(), $('modesList').children.length, $('modesList').children.indexOf($('modesEdit'))]));
            })();
            """);
        Assert.Equal("[" + Kept + ""","normal",6,4]""", r.GetRawText());   // the title, three modes, the editor, New mode
    }

    [Fact]
    public void Editor_ModePressAnswersWhileTyping_TheFieldKeepsKeyboardCaretAndText()
    {
        var r = RunPanel(FocusDom + """
            (async () => {
              mpEditMode('eco');
              answers = [{ status: 200, body: view({ activeModeId: 'quiet' }) }];
              const p = mpSelect('quiet');
              type('Eco at night', 5);   // typed while the press is out
              await p;
              console.log(JSON.stringify([said(), active()]));
            })();
            """);
        Assert.Equal("[" + Kept + ""","quiet"]""", r.GetRawText());
    }

    [Fact]
    public void Editor_AnotherModesDeleteAnswersWhileTyping_TheFieldKeepsKeyboardCaretAndText()
    {
        var r = RunPanel(FocusDom + """
            (async () => {
              mpEditMode('eco');
              const v = view({}); v.settings.modes = v.settings.modes.filter((m) => m.id !== 'quiet');
              answers = [{ status: 200, body: v }];
              const p = mpDeleteMode('quiet');
              type('Eco at night', 5);
              await p;
              console.log(JSON.stringify([said(), walk($('modesList'), (x) => x.className === 'mode').length]));
            })();
            """);
        Assert.Equal("[" + Kept + ",2]", r.GetRawText());
    }

    [Fact]
    public void Editor_SaveRefusedWhileTyping_TheRebuiltFieldHasKeyboardCaretAndText()
    {
        // a refusal rebuilds the editor with its problems: the keyboard goes on in the same field
        var r = RunPanel(FocusDom + """
            (async () => {
              mpEditMode('eco');
              answers = [{ status: 400, body: 'flagWord: normal, eco or emergency' }];
              const p = mpSaveMode();
              type('Eco at night', 5);
              await p;
              const s = said();
              console.log(JSON.stringify({ name: s.name, text: s.text, caret: s.caret, draft: s.draft, problem: errOf($('modesEdit'), 'flagWord') }));
            })();
            """);
        Assert.Equal("""{"name":"name","text":"Eco at night","caret":[5,5],"draft":"Eco at night","problem":"errPick"}""", r.GetRawText());
    }

    [Fact]
    public void Editor_PanelsFirstRoundEndsWhileTyping_TheRebuiltFieldHasKeyboardCaretAndText()
    {
        var r = RunPanel(FocusDom + """
            (async () => {
              mpEditMode('eco');
              answers = [{ status: 200, body: CAT }, { status: 200, body: VIEW }, { status: 200, body: {} }];
              const p = mpOpen();
              type('Eco at night', 5);
              await p;
              const s = said();
              console.log(JSON.stringify({ name: s.name, text: s.text, caret: s.caret, draft: s.draft }));
            })();
            """);
        Assert.Equal("""{"name":"name","text":"Eco at night","caret":[5,5],"draft":"Eco at night"}""", r.GetRawText());
    }
}
