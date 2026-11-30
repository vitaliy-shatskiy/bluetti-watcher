namespace BluettiWatcher.Tests;

/// <summary>A focused chart walks its points on the bare arrows; with Alt, Ctrl or Meta the key stays the browser's (Alt+Left = back).</summary>
public sealed partial class PageI18nTests
{
    [Fact]
    public void Chart_ArrowWithAModifier_LeftToTheBrowser()
    {
        string test = History + """
            show();
            $('chart').onfocus();
            const out = {}, at = attrs.chart['aria-valuenow'];
            for (const m of ['altKey', 'ctrlKey', 'metaKey']) {
              let stopped = false;
              $('chart').onkeydown({ key: 'ArrowLeft', [m]: true, preventDefault() { stopped = true; } });
              out[m] = stopped;
            }
            out.still = attrs.chart['aria-valuenow'] === at;
            out.bare = key('chart', 'ArrowLeft');
            console.log(JSON.stringify(out));
            """;
        Assert.Equal("""{"altKey":false,"ctrlKey":false,"metaKey":false,"still":true,"bare":true}""", RunScript(WholePage(Page(), test)));
    }
}
