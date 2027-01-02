namespace BluettiWatcher.Tests;

/// <summary>The number cards name what they count, say each fact once and say when a figure is not measured. Run in Jint over the whole page script.</summary>
public sealed partial class PageI18nTests
{
    // 20 cuts in the stored history: two rows on battery, then two on mains
    private const string ManyCuts = """
        const many = []; for (let i = 0; i < 80; i++) many.push({ t: now0 - 100 * 3600000 + i * 900000, soc: 50 - (i % 4), load: 150, inp: 0, mains: i % 4 > 1, volt: 230, hz: 50 });
        longCache[720] = { at: now0, gap: 2700000, rows: many }; longCache[168] = { at: now0, gap: 900000, rows: many };
        """;

    [Fact]
    public void Cuts_MoreThanShown_ShowAllListsThemAll()
    {
        string test = NoRecentReading + ManyCuts + """
            show();
            const count = () => (html('cuts').match(/<tr>/g) || []).length;
            const out = [count(), html('cuts').includes(t('cutsAll', { n: 20 }))];
            $('cuts').onclick({ target: { closest: () => ({}) } });
            out.push(count(), html('cuts').includes(t('cutsAll', { n: 20 })));
            console.log(JSON.stringify(out));
            """;
        Assert.Equal("[9,true,20,false]", RunScript(WholePage(Page(), test)));   // eight cuts and the button's row, then every cut
    }

    [Fact]
    public void Cuts_ReadingsStoppedDuringACut_LengthIsAtLeast()
    {
        string test = NoRecentReading + """
            const open = rows.map((r, i) => ({ ...r, mains: i < 100 }));
            longCache[720] = { at: now0, gap: 2700000, rows: open }; longCache[168] = { at: now0, gap: 900000, rows: open };
            show();
            console.log(JSON.stringify([html('cuts').includes(t('cutLost')), html('cuts').includes(t('atLeast', { d: '5 h 00 min' })), html('cuts').includes(t('unknown'))]));
            """;
        Assert.Equal("[true,true,false]", RunScript(WholePage(Page(), test)));
    }

    [Fact]
    public void Kpi_LowestCharge_SaysTheLowestOnce()
    {
        string test = NoRecentReading + ManyCuts + """
            show();
            const k = html('battKpis');
            console.log(JSON.stringify([I18N.en.kDeepest, I18N.en.kAvgLoad, (k.match(/49%/g) || []).length, k.includes('from 50%')]));
            """;
        Assert.Equal("""["Lowest charge","Average load on battery",1,true]""", RunScript(WholePage(Page(), test)));
    }

    [Fact]
    public void Numbers_LargeEnergyIsInKilowattHoursAndPercentHasOneStyle()
    {
        Assert.Equal("""["9999 Wh","23.2 kWh"]""", RunScript(WholePage(Page(), "console.log(JSON.stringify([uWh(9999), uWh(23181)]));")));
        var (start, _, end) = Blocks(Page().Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.Empty(DictEntry().Matches(Page().Replace("\r\n", "\n", StringComparison.Ordinal)[start..end]).Where(m => m.Groups[2].Value.Contains("} %", StringComparison.Ordinal)).Select(m => m.Groups[1].Value));
    }

    [Fact]
    public void LastReadings_None_SaysSo()
    {
        string test = NoRecentReading + ManyCuts + "show(); console.log(html('rows').includes(t('noneRecordedYet')));";
        Assert.Equal("true", RunScript(WholePage(Page(), test)));
    }

    [Fact]
    public void Legend_ThresholdLines_AreNamedWithTheirLevels()
    {
        string test = NoRecentReading + ManyCuts + """
            const els = ['emergencyAt', 'stopAt'].map((th) => ({ dataset: { th }, textContent: '' }));
            document.querySelectorAll = (s) => (s === '[data-th]' ? els : []);
            show();
            console.log(JSON.stringify([els.map((e) => e.textContent), els.map((e) => t('legend_' + e.dataset.th, { p: lastNow.thresholds[e.dataset.th] }))]));
            """;
        string[][] r = System.Text.Json.JsonSerializer.Deserialize<string[][]>(RunScript(WholePage(Page(), test)))!;
        Assert.Equal(r[1], r[0]);
        Assert.Contains("20%", r[0][0], StringComparison.Ordinal);
        Assert.Equal(2, Page().Split("data-th=\"").Length - 1);
    }

    [Fact]
    public void Failure_CopyDetails_IsAnIconWithANameThatCopiesTheServiceText()
    {
        string page = Page();
        Assert.Contains("mpCopyDetails(a.detail)", page, StringComparison.Ordinal);
        Assert.Contains("mpCopyDetails((v.problems || []).join('; '))", page, StringComparison.Ordinal);
        var r = RunPanel("""
            let wrote = ''; navigator = { clipboard: { writeText: (x) => { wrote = x; return { then() {} }; } } };
            const b = mpCopyDetails('exit 1: boom');
            b.onclick();
            console.log(JSON.stringify({ name: b.attrs['aria-label'], text: b.textContent, wrote, none: mpCopyDetails('') }));
            """);
        Assert.Equal("""{"name":"copyDetails","text":"","wrote":"exit 1: boom","none":null}""", r.GetRawText());
    }

    [Fact]
    public void Schedule_OneQueue_IsNamedInTheHeaderAndOnce()
    {
        var r = PageDtekBannerTests.RunDtek("""
            const two = { queue: null, queues: ['GPV1.1', 'GPV4.1'], windows: [...W().windows, { queue: 'GPV4.1', today: '06:00-09:00', tomorrow: '', intervals: [iv(27, '06:00', '09:00', 'GPV4.1')] }] };
            const top = (o) => { const p = paint(Object.assign(W(), o), null); return `${p.dtekQueue.text}|${(p.dtekPill.html + p.dtekGrid.html + p.dtekBody.html).includes('yourQueue')}`; };
            console.log(JSON.stringify({ one: top({}), noSchedule: top({ state: 'none', nextStart: null, nextEnd: null, windows: [] }),
              single: top({ queue: null }), two: top(two), missing: top({ nextStart: null, nextEnd: null, windows: [{ queue: 'GPV1.1', today: '', tomorrow: '', intervals: [] }] }) }));
            """);
        foreach (string k in new[] { "one", "noSchedule", "single" })   // beside the title, with a schedule or without one
            Assert.Equal("yourQueue{\"q\":\"1.1\"}|false", r.GetProperty(k).GetString());
        foreach (string k in new[] { "two", "missing" })   // several queues, or one the banner names as missing: none is named there
            Assert.Equal("|false", r.GetProperty(k).GetString());
    }

    [Fact]
    public void OutageUrl_SitsUnderADisclosure()
    {
        Assert.Matches("<details[^>]*><summary><span data-i18n=\"modesAdvanced\"></span></summary>(?:(?!</details>).)*<label for=\"outageUrl\"", Page().Replace("\r\n", " ", StringComparison.Ordinal).Replace('\n', ' '));
    }
}
