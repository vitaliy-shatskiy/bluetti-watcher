using System.Text.Json;

namespace BluettiWatcher.Tests;

/// <summary>
/// The header says what the page knows: a silent station's last reading and how long it has been silent, a service that
/// stopped answering, the range a silent station's chart opens on. Run in Jint over the whole page script.
/// </summary>
public sealed partial class PageI18nTests
{
    // the stub DOM records no children: the title's and the sub line's parts are caught here
    private const string HeaderCapture = """
        const parts = {};
        for (const id of ['title', 'readAt']) $(id).replaceChildren = (...a) => { parts[id] = a.map((x) => (typeof x === 'string' ? x : x.textContent)); };
        """;

    [Fact]
    public void Render_HistoryButNoReadingIn26Hours_HeaderNamesTheModelTheLastReadingAndTheSilence()
    {
        string test = NoRecentReading + HeaderCapture + """
            lastNow.type = 'AC200PL';
            longCache[720] = { at: now0, gap: 2700000, rows }; longCache[168] = { at: now0, gap: 900000, rows };
            show();
            const last = rows[rows.length - 1].t, d = new Date(last), p2 = (n) => String(n).padStart(2, '0');
            const at = `${p2(d.getDate())}.${p2(d.getMonth() + 1)}.${d.getFullYear()} ${p2(d.getHours())}:${p2(d.getMinutes())}`;
            const out = { title: parts.title, sub: parts.readAt, want: t('lastReadingAt', { at }), stale: $('staleChip').hidden, chip: $('staleChip').lastChild.textContent,
              wantChip: t('noReadingFor', { d: '1 ' + t('uD') + ' 6 ' + t('uH') }) };
            // no history at all: no readings yet, no silence to count
            longCache[720] = { at: now0, gap: 2700000, rows: [] }; longCache[168] = { at: now0, gap: 900000, rows: [] };
            show();
            out.emptyTitle = parts.title; out.emptySub = parts.readAt; out.emptyStale = $('staleChip').hidden; out.none = t('noReadings');
            console.log(JSON.stringify(out));
            """;
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), test)));
        var r = doc.RootElement;
        Assert.Equal(["Bluetti Watcher", "AC200PL"], r.GetProperty("title").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal([r.GetProperty("want").GetString()], r.GetProperty("sub").EnumerateArray().Select(e => e.GetString()));
        Assert.False(r.GetProperty("stale").GetBoolean());
        Assert.Equal(r.GetProperty("wantChip").GetString(), r.GetProperty("chip").GetString());
        Assert.Equal(["Bluetti Watcher", r.GetProperty("none").GetString()], r.GetProperty("emptyTitle").EnumerateArray().Select(e => e.GetString()));
        Assert.Empty(r.GetProperty("emptySub").EnumerateArray());
        Assert.True(r.GetProperty("emptyStale").GetBoolean());
    }

    [Fact]
    public void Load_ServiceStopsAnswering_HeaderGreysTheLiveStateAndSaysSince()
    {
        string test = NoRecentReading + FreshReading + """
            const flags = {}; document.body.classList = { toggle: (c, on) => { flags[c] = on; } };
            show();
            const out = { before: !!flags.down, grid: $('gridChip').className };
            fetch = () => Promise.reject(new Error('refused'));
            load().then(() => {
              const d = new Date(), e = new Date(d - 60000), p2 = (n) => String(n).padStart(2, '0');
              out.down = !!flags.down; out.downGrid = $('gridChip').className; out.chip = $('staleChip').lastChild.textContent; out.stale = $('staleChip').hidden;
              out.wantChip = [t('serviceDownSince', { at: `${p2(d.getHours())}:${p2(d.getMinutes())}` }), t('serviceDownSince', { at: `${p2(e.getHours())}:${p2(e.getMinutes())}` })];
              // the service answers again: the live state is back
              fetch = () => Promise.resolve({ ok: true, status: 200, text: () => Promise.resolve(JSON.stringify(lastNow)), json: () => Promise.resolve({ rows: [] }) });
              return load(true);
            }).then(() => { out.back = !!flags.down; console.log(JSON.stringify(out)); });
            """;
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), test)));
        var r = doc.RootElement;
        Assert.False(r.GetProperty("before").GetBoolean());
        Assert.True(r.GetProperty("down").GetBoolean());
        Assert.Equal("chip", r.GetProperty("downGrid").GetString());   // neither green nor amber: the state is not known now
        Assert.False(r.GetProperty("stale").GetBoolean());
        Assert.Contains(r.GetProperty("chip").GetString(), r.GetProperty("wantChip").EnumerateArray().Select(e => e.GetString()));
        Assert.False(r.GetProperty("back").GetBoolean());
    }

    [Fact]
    public void Show_RepaintWhileTheServiceIsDown_KeepsTheDownChipAndTheNeutralGridChip()
    {
        // a language switch repaints the last answer while nothing answers
        string test = NoRecentReading + FreshReading + """
            document.body.classList = { toggle() {} };
            show();
            fetch = () => Promise.reject(new Error('refused'));
            load().then(() => {
              const said = $('staleChip').lastChild.textContent;
              show();
              console.log(JSON.stringify([$('staleChip').hidden, $('staleChip').lastChild.textContent === said, $('gridChip').className]));
            });
            """;
        Assert.Equal("""[false,true,"chip"]""", RunScript(WholePage(Page(), test)));
    }

    [Fact]
    public void Dictionary_DryRunAndServiceDown_AreWordedForAPerson()
    {
        const string test = """
            console.log(JSON.stringify([I18N.en.dryRun, I18N.uk.dryRun, I18N.en.serviceDownSince, I18N.uk.serviceDownSince]));
            """;
        Assert.Equal("""["Test mode, nothing is switched","Тестовий режим, нічого не перемикається","Service not answering since {at}","Сервіс не відповідає з {at}"]""",
            RunScript(WholePage(Page(), test)));
    }

    [Fact]
    public void Render_LastReadingOlderThanTheRange_ChartOpensOnTheSmallestRangeHoldingIt()
    {
        // 8 h stored, the newest row 30 h old: 7 days is the smallest range that holds it; a range the user then picks stays
        string test = NoRecentReading + """
            localStorage.getItem = () => '8';
            const pressed = {}, btns = [1, 4, 8, 24, 168, 720].map((h) => ({ dataset: { h: String(h) }, setAttribute: (k, v) => { if (v === 'true') pressed.h = h; } }));
            document.querySelectorAll = (s) => (s === '#rangeSeg button' ? btns : []);
            longCache[720] = { at: now0, gap: 2700000, rows }; longCache[168] = { at: now0, gap: 900000, rows };
            show();
            const out = { opened: pressed.h };
            btns[2].onclick(); show();
            out.picked = pressed.h;
            console.log(JSON.stringify(out));
            """;
        Assert.Equal("""{"opened":168,"picked":8}""", RunScript(WholePage(Page(), test)));
    }

    [Fact]
    public void Render_PlanChip_NamesItselfAsThePowerPlan()
    {
        string test = NoRecentReading + FreshReading + """
            mpView = true; lastNow.powerPlan = { id: 'balanced', name: 'Balanced' };
            show();
            console.log(JSON.stringify([$('planChip').lastChild.textContent, t('planChipText', { p: t('activeBalanced') })]));
            """;
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), test)));
        var r = doc.RootElement.EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal(r[1], r[0]);
        Assert.NotEqual("planChipText", r[1]);
    }

    [Fact]
    public void Css_Phone_ModelWordGoesOnItsOwnLine()
    {
        Assert.Matches(@"@media\(max-width:600px\)\{[^\n]*\.brand h1 \.model\{display:block", Page());
    }
}
