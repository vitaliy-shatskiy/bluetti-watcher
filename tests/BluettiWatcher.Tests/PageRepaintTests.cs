using System.Reflection;
using BluettiWatcher.DtekWatcher;

namespace BluettiWatcher.Tests;

/// <summary>What a minute's repaint leaves as it was: the keyboard on a copy icon, the tip of a chart walked by the keyboard.</summary>
public sealed partial class PageI18nTests
{
    [Fact]
    public void Refresh_CopyIconFocused_TheKeyboardIsOnTheRebuiltIcon()
    {
        var r = RunPanel("""
            const roots = () => Object.values(__ids), holds = (root, e) => walk(root, (x) => x === e).length > 0;
            El.prototype.closest = function () { return roots().find((x) => holds(x, this)) || null; };
            El.prototype.querySelectorAll = function (sel) { const act = /data-act="([\w-]+)"/.exec(sel)[1]; return walk(this, (x) => x.attrs['data-act'] === act); };
            El.prototype.focus = function () { document.activeElement = this; };
            Object.defineProperty(El.prototype, 'isConnected', { get() { return roots().some((x) => holds(x, this)); } });
            (async () => {
              mpPaintTop();
              const icons = () => walk($('modesStatus'), (x) => x.attrs['data-act'] === 'copy-details'), old = icons()[1];
              old.focus();
              answers = [{ status: 200, body: VIEW }];
              await mpRefresh();
              await null;
              console.log(JSON.stringify({ rebuilt: !old.isConnected, focused: icons().indexOf(document.activeElement) }));
            })();
            """);
        Assert.Equal("""{"rebuilt":true,"focused":1}""", r.GetRawText());
    }

    [Fact]
    public void Show_CopyIconFocused_TheKeyboardIsOnTheRebuiltIcon()
    {
        string test = NoRecentReading + """
            (async () => {
              const icon = () => ({ gone: false, focused: 0, getAttribute: (k) => (k === 'data-act' ? 'copy-details' : null), closest: () => box, focus() { this.focused++; document.activeElement = this; }, get isConnected() { return !this.gone; } });
              let icons = [icon()];
              const box = { querySelectorAll: () => icons }, old = icons[0];
              old.focus();
              // what the paint does to the icon: the old one leaves the page, a new one takes its place
                  Object.defineProperty(lastNow, 'note', { get() { if (!old.gone) { old.gone = true; icons = [icon()]; document.activeElement = null; } return ''; } });
              show();
              await null;
              console.log(JSON.stringify({ rebuilt: old.gone, focused: icons[0].focused }));
            })();
            """;
        Assert.Equal("""{"rebuilt":true,"focused":1}""", RunScript(WholePage(Page(), test)));
    }

    [Theory]
    [InlineData(true, """["[data-day=\"tomorrow\"]:not([disabled])","focused tomorrow"]""")]
    [InlineData(false, """["[data-day=\"tomorrow\"]:not([disabled])","[data-day=\"today\"]","focused today"]""")]   // tomorrow's button is off since midnight
    public void Show_DayButtonFocused_TheKeyboardStaysOnTheDayButtons(bool open, string expected)
    {
        string test = NoRecentReading + $$"""
            const said = [], button = (name) => ({ focus() { said.push('focused ' + name); } });
            document.activeElement = { dataset: { day: 'tomorrow' } };
            $('dtekTabs').querySelector = (s) => { said.push(s); return s.includes('tomorrow') ? ({{(open ? "true" : "false")}} ? button('tomorrow') : null) : button('today'); };
            show();
            console.log(JSON.stringify(said));
            """;
        Assert.Equal(expected, RunScript(WholePage(Page(), test)));
    }

    [Fact]
    public void Chart_RepaintUnderTheKeyboardTip_TheTipSaysTheRepaintedPoint()
    {
        string test = History + """
            show();
            document.activeElement = $('chart');
            $('chart').onfocus(); key('chart', 'Home');
            const tip = $('tip'), before = tip.textContent;
            rows.forEach((r) => { r.load += 7; });
            show();
            const out = { moved: tip.textContent !== before, same: tip.textContent.split('\n').join(', ') === attrs.chart['aria-valuetext'], shown: tip.style.display };
            // a tip the pointer put there, or one that is hidden, is not the keyboard's to repaint
            tip.textContent = 'pointer'; show(); out.pointer = tip.textContent;
            key('chart', 'Home'); tip.style.display = 'none'; show(); out.hidden = tip.style.display;
            console.log(JSON.stringify(out));
            """;
        Assert.Equal("""{"moved":true,"same":true,"shown":"block","pointer":"pointer","hidden":"none"}""", RunScript(WholePage(Page(), test)));
    }

    [Fact]
    public void Chart_RepaintLeavesNoPoint_TheKeyboardTipIsHidden()
    {
        string test = History + """
            show();
            document.activeElement = $('chart');
            $('chart').onfocus();
            longCache[720] = { at: now0, gap: 2700000, rows: [] }; longCache[168] = { at: now0, gap: 900000, rows: [] };
            show();
            console.log($('tip').style.display);
            """;
        Assert.Equal("none", RunScript(WholePage(Page(), test)));
    }

    /// <summary>n_dtek_dataset_failed and n_dtek_site_failed print the read's code: the service has no code without its own word.</summary>
    [Theory]
    [InlineData("Network")]
    [InlineData("Blocked")]
    [InlineData("Format")]
    [InlineData("Refused")]
    [InlineData("Stale")]
    public void NoteText_FailedRead_EveryCodeOfTheServiceHasItsWordInBothLanguages(string status)
    {
        Assert.Equal(["Ok", "Network", "Blocked", "Format", "Refused", "Stale"], Enum.GetNames<DtekStatus>());
        var codeOf = typeof(DtekWatcherService).GetMethod("Class", BindingFlags.NonPublic | BindingFlags.Static)!;
        string code = (string)codeOf.Invoke(null, [Enum.Parse<DtekStatus>(status)])!;
        string test = $$"""
            const of = (l) => { lang = l; return ['dtek-dataset-failed', 'dtek-site-failed'].map((c) => noteText({ code: c, text: 'x', args: ['{{code}}', ''] })); };
            console.log(JSON.stringify([of('en').every((s) => s.includes(`(${I18N.en['v_{{code}}']})`)), of('uk').every((s) => s.includes(`(${I18N.uk['v_{{code}}']})`))]));
            """;
        Assert.Equal("[true,true]", RunScript(WholePage(Page(), test)));
    }
}
