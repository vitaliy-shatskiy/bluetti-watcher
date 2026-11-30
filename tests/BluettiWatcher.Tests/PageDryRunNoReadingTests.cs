namespace BluettiWatcher.Tests;

/// <summary>A dry run says so in the header with or without a reading in the last 26 hours.</summary>
public sealed partial class PageI18nTests
{
    [Fact]
    public void Header_DryRunWithNoReadingIn26Hours_SaysTestMode()
    {
        string test = NoRecentReading + """
            let sub = []; $('readAt').replaceChildren = (...a) => { sub = a.map((x) => (typeof x === 'string' ? x : x.textContent)); };
            lastNow.dryRun = true;
            show();
            const none = sub.includes(t('dryRun'));
            longCache[720] = { at: now0, gap: 2700000, rows }; longCache[168] = { at: now0, gap: 900000, rows };
            show();
            console.log(JSON.stringify({ none, history: sub.includes(t('dryRun')) }));
            """;
        Assert.Equal("""{"none":true,"history":true}""", RunScript(WholePage(Page(), test)));
    }
}
