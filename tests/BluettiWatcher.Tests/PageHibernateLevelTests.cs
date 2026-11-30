namespace BluettiWatcher.Tests;

/// <summary>The hibernate row names the level it acts at, and follows the level of each answer. Run in Jint over the page's own script.</summary>
public sealed partial class PageI18nTests
{
    [Fact]
    public void MpPaintTop_HibernateRow_NamesTheLevelInForce()
    {
        var r = RunPanel("""
            const label = () => { mpPaintTop(); return walk($('modesHib'), (e) => e.tagName === 'LABEL' && e.htmlFor === 'ms-hibernate')[0].textContent; };
            var lastNow = null;
            const out = [label()];
            lastNow = { thresholds: { hibernateAt: 5 } }; out.push(label());
            lastNow = { thresholds: { hibernateAt: 5 }, effectiveThresholds: { hibernateAt: 12 } }; out.push(label());
            console.log(JSON.stringify(out));
            """);
        Assert.Equal("""["setHibernate","setHibernateAt{\"p\":5}","setHibernateAt{\"p\":12}"]""", r.GetRawText());
    }

    [Fact]
    public void Show_ReadingsComeAfterTheSettings_TheHibernateRowTakesTheLevelAtOnce()
    {
        // the modes view is painted before the first /api/now answer, so the row first stands without a level
        string test = NoRecentReading + """
            mpView = true;
            $('ms-hibernate-l').textContent = t('setHibernate');
            show();
            const out = [$('ms-hibernate-l').textContent];
            lastNow.effectiveThresholds = { ...lastNow.thresholds, hibernateAt: 12 }; show();
            out.push($('ms-hibernate-l').textContent);
            console.log(JSON.stringify(out));
            """;
        Assert.Equal("""["Hibernate at 5%","Hibernate at 12%"]""", RunScript(WholePage(Page(), test)));
    }
}
