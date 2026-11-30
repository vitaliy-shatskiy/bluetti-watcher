namespace BluettiWatcher.Tests;

/// <summary>An editor open on a mode another page deletes: the draft stays in view and says so, Save adds it again. Run over <see cref="FocusDom"/>.</summary>
public sealed partial class PageI18nTests
{
    private const string GoneDom = FocusDom + """
        const gone = (o) => { const v = view(o); v.settings.modes = v.settings.modes.filter((m) => m.id !== 'quiet'); return v; };
        const seen = () => [$('modesEdit').isConnected && $('modesList').contains($('modesEdit')), walk($('modesEdit'), (x) => x.className === 'msg bad').map((x) => x.textContent).join()];
        const held = () => { const s = said(); return [s.name, s.text, s.caret, s.draft]; };
        """;

    [Fact]
    public void Editor_ModeDeletedOnAnotherPageWhileTyping_DraftStaysInViewAndSaysSo()
    {
        var r = RunPanel(GoneDom + """
            (async () => {
              mpEditMode('quiet'); type('Quiet night', 5);
              answers = [{ status: 200, body: gone({}) }];
              await mpRefresh();
              const first = [seen(), held()];
              answers = [{ status: 200, body: gone({ activeModeId: 'normal' }) }];
              await mpRefresh();   // the next minute
              console.log(JSON.stringify([first, seen(), held()]));
            })();
            """);
        Assert.Equal("""[[[true,"modesGoneDraft"],["name","Quiet night",[5,5],"Quiet night"]],[true,"modesGoneDraft"],["name","Quiet night",[5,5],"Quiet night"]]""", r.GetRawText());
    }

    [Fact]
    public void Editor_ModeDeletedOnAnotherPageSeenInAPressAnswer_SaveAddsItAgain()
    {
        var r = RunPanel(GoneDom + """
            (async () => {
              mpEditMode('quiet'); type('Quiet night', 5);
              answers = [{ status: 200, body: gone({}) }];
              await mpSelect('normal');
              const shown = seen();
              answers = [{ status: 200, body: VIEW }];
              fetches.length = 0;
              await mpSaveMode();
              const b = JSON.parse(fetches[0].body);
              console.log(JSON.stringify([shown, fetches[0].method, fetches[0].url, b.id, b.name, b.actions.length, mpDraft]));
            })();
            """);
        Assert.Equal("""[[true,"modesGoneDraft"],"POST","/api/modes","quiet","Quiet night",1,null]""", r.GetRawText());
    }

    [Fact]
    public void Editor_OwnDeleteStillSwitching_ClosesTheEditorAndSaysNothingOfAnotherPage()
    {
        var r = RunPanel(GoneDom + """
            (async () => {
              setTimeout = (f) => f();
              mpEditMode('quiet');
              answers = [{ status: 202, body: gone({ pending: true }) }, { status: 200, body: gone({}) }];
              await mpDeleteMode('quiet');
              console.log(JSON.stringify([mpDraft, $('modesEdit').hidden, mpMsg.text]));
            })();
            """);
        Assert.Equal("""[null,true,"modesDeleted{\"n\":\"Quiet\"}"]""", r.GetRawText());
    }
}
