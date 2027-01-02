using System.Text.Json;
using System.Text.RegularExpressions;

namespace BluettiWatcher.Tests;

/// <summary>
/// The schedule card's banner, run in Jint over the page's own renderDtek: the station's reading wins over the plan (power
/// back early, an outage the schedule does not have), else the planned outage or the time until the next one.
/// </summary>
public sealed class PageDtekBannerTests
{
    /// <summary>27.11.2026 12:00 Kyiv (10:00 UTC): inside the planned window 10:00-14:00, the next one 18:00-20:00.</summary>
    internal const string Fixture = """
        let NOW = Date.UTC(2026, 10, 27, 10, 0);
        const iv = (d, a, b, q) => ({ start: `2026-11-${d}T${a}:00+02:00`, end: `2026-11-${d}T${b}:00+02:00`, queues: [q || 'GPV1.1'] });
        const W = () => ({ state: 'ok', queue: 'GPV1.1', queues: ['GPV1.1'], queueSource: 'config', queueOrigin: 'manual', queueContradictions: 0, queueSet: [],
          source: 'dataset', update: '27.11.2026 09:00', collectedAt: '2026-11-27T09:30:00+02:00', datasetState: 'ok', siteState: 'off',
          today: '27.11.2026', tomorrow: '28.11.2026', nextStart: '2026-11-27T10:00:00+02:00', nextEnd: '2026-11-27T14:00:00+02:00', nextQueue: 'GPV1.1', nextQueues: ['GPV1.1'],
          return: '2026-11-27T14:00:00+02:00', batteryLasts: 'yes', overdue: false, planChanges: 0, lateBackMin: null, lateCuts: 0, notes: [], note: '',
          windows: [{ queue: 'GPV1.1', today: '10:00-14:00, 18:00-20:00', tomorrow: '', intervals: [iv(27, '10:00', '14:00'), iv(27, '18:00', '20:00')] }] });
        """;

    private static string Line(string page, string pattern)
    {
        var m = Regex.Match(page, pattern, RegexOptions.Multiline);
        Assert.True(m.Success, $"{pattern} is not where the test reads it");
        return m.Value;
    }

    /// <summary>
    /// Runs the page's renderDtek (with dtf, kyivZone, kyivOffsetDiffers, factMinutes, pad and qd) in Kyiv time at the fixture's
    /// NOW, after the fixture; `paint(w, mainsOn, hist, day)` renders and returns the painted elements by id.
    /// </summary>
    internal static JsonElement RunDtek(string test)
    {
        string page = PageI18nTests.Page().Replace("\r\n", "\n", StringComparison.Ordinal);
        string code = string.Join("\n", Line(page, @"^const pad = .*;$"), Line(page, @"^const qd = .*;$"),
            PageI18nTests.FunctionText(page, "dtf"), PageI18nTests.FunctionText(page, "kyivZone"), PageI18nTests.FunctionText(page, "kyivOffsetDiffers"),
            PageI18nTests.FunctionText(page, "factMinutes"), PageI18nTests.FunctionText(page, "renderDtek"));
        string script = Fixture + "\n" + $$"""
            const src = {{JsonSerializer.Serialize(code)}};
            const RealDate = Date;
            class FakeDate extends RealDate { constructor(...a) { if (a.length) super(...a); else super(NOW); } static now() { return NOW; } }
            let els = {};
            const $ = (id) => els[id] || (els[id] = { id, hidden: false, innerHTML: '', textContent: '', className: '', disabled: false, lastChild: {}, attrs: {}, setAttribute(k, v) { this.attrs[k] = String(v); } });
            const t = (k, p) => (p ? k + JSON.stringify(p) : k);
            const val = (c) => String(c ?? ''), notesText = () => '', has = () => false;
            const render = new Function('Date', '$', 't', 'val', 'notesText', 'has', 'var dtekDay = ""; function show() {}\n' + src + '\nreturn (day, ...a) => { dtekDay = day || ""; renderDtek(...a); };')(FakeDate, $, t, val, notesText, has);
            const paint = (w, mainsOn, hist, day) => { els = {}; render(day, w, { hibernateAt: 10 }, mainsOn, hist); const out = {}; for (const k of Object.keys(els)) out[k] = { html: els[k].innerHTML, text: els[k].textContent, hidden: els[k].hidden }; return out; };
            """ + "\n" + test;
        return JsonElement.Parse(PageI18nTests.RunScript(script, "Europe/Kyiv"));
    }

    [Fact]
    public void RenderDtek_MainsUnknownOutsideWindow_ShowsTheLastsChipOrTheLineNeverNeither()
    {
        var r = RunDtek("""
            const w = (mains) => { const o = paint(Object.assign(W(), { nextStart: '2026-11-27T18:00:00+02:00', nextEnd: '2026-11-27T20:00:00+02:00', return: '2026-11-27T15:30:00+02:00', batteryLasts: 'yes', socAtReturn: 17 }), mains); return o.dtekPill.html + o.dtekBody.html; };
            console.log(JSON.stringify({ unknown: w(null), on: w(true), off: w(false) }));
            """);
        foreach (string k in new[] { "unknown", "on", "off" })
        {
            string html = r.GetProperty(k).GetString()!;
            Assert.True(html.Contains("lastsYes", StringComparison.Ordinal) ^ html.Contains("class=\"dside", StringComparison.Ordinal), k + ": " + html);
        }
    }

    // Emergency outages, or a schedule not confirmed for long: the card gives no time of return and no "power until".
    [Fact]
    public void RenderDtek_PlanNotInForceOrStale_PromisesNoTimeOfReturn()
    {
        var r = RunDtek("""
            const card = (o, mains) => { const p = paint(Object.assign(W(), { return: null, batteryLasts: mains === false ? 'unknown' : null, batteryUntil: '2026-11-27T19:30:00+02:00', siteUrl: 'https://site.example/ua/shutdowns' }, o), mains);
              return { pill: p.dtekPill.html, body: p.dtekBody.html, grid: p.dtekGrid.html, chip: els.dtekChip.lastChild.textContent + ' ' + els.dtekChip.className }; };
            const E = { emergency: true }, S = { state: 'stale' }, later = { nextStart: '2026-11-27T18:00:00+02:00', nextEnd: '2026-11-27T20:00:00+02:00' };
            console.log(JSON.stringify({ emergencyOff: card(E, false), emergencyOn: card(E, true), emergencyUnknown: card(E, null),
              emergencyNoPlan: card({ emergency: true, state: 'none', nextStart: null, nextEnd: null, windows: [] }, false),
              emergencyTwo: card({ emergency: true, queue: null, queues: ['GPV1.1', 'GPV2.1'] }, false), staleTwo: card({ state: 'stale', queue: null, queues: ['GPV1.1', 'GPV2.1'] }, false),
              staleOverdueOn: card({ ...S, ...later, overdue: true, overdueMin: 40, plannedReturn: '2026-11-27T11:20:00+02:00' }, true),
              staleOverdueOff: card({ ...S, ...later, overdue: true, overdueMin: 40, plannedReturn: '2026-11-27T11:20:00+02:00' }, false), staleOverdueUnknown: card({ ...S, ...later, overdue: true, overdueMin: 40, plannedReturn: '2026-11-27T11:20:00+02:00' }, null),
              staleBackEarly: card(S, true), emergencyGone: card({ ...E, nextStart: null, nextEnd: null, windows: [{ queue: 'GPV1.1', today: '', tomorrow: '', intervals: [] }] }, true),
              maybeOff: card({ emergency: null }, false), maybeOn: card({ emergency: null, ...later }, true),
              staleOff: card(S, false), staleOffLater: card({ ...S, ...later }, false), staleOn: card({ ...S, ...later }, true), staleOver: card({ ...S, nextStart: null, nextEnd: null }, true) }));
            """);
        string Html(string k, string part) => r.GetProperty(k).GetProperty(part).GetString()!;
        foreach (var c in r.EnumerateObject())
        {
            string all = c.Value.GetProperty("pill").GetString()! + c.Value.GetProperty("body").GetString();
            foreach (string promise in new[] { "dtekOnUntil", "forecastLasts", "lastsYes", "lastsUnknown", "expectedReturn", "cutNow", "dtekNoCuts" })
                Assert.False(all.Contains(promise, StringComparison.Ordinal), $"{c.Name}: {promise} in {all}");
            Assert.DoesNotContain("dtekFromTo", c.Value.GetProperty("pill").GetString()!, StringComparison.Ordinal);   // the times as text are in Details only
            Assert.Contains("href=\"https://site.example/ua/shutdowns\"", c.Value.GetProperty("grid").GetString()!, StringComparison.Ordinal);
        }
        foreach (string k in new[] { "emergencyOff", "emergencyNoPlan" })
        {
            Assert.Contains("dtekEmergency</b><span>dtekReturnUnknown</span><span class=\"dside\">dtekBatteryTo{\"at\":\"19:30\"}</span></div>", Html(k, "pill"), StringComparison.Ordinal);
            Assert.Equal("dtekNotInForce chip warn", Html(k, "chip"));
            Assert.DoesNotContain("dtekStaleWhy", Html(k, "body"), StringComparison.Ordinal);
        }
        Assert.Contains("dtekEmergency</b><span>dtekEmergencyOn</span>", Html("emergencyOn", "pill"), StringComparison.Ordinal);
        Assert.DoesNotContain("dtekBatteryTo", Html("emergencyOn", "pill"), StringComparison.Ordinal);
        Assert.Contains("dtekEmergency</b></div>", Html("emergencyUnknown", "pill"), StringComparison.Ordinal);
        foreach (string k in new[] { "staleOff", "staleOffLater", "staleOverdueOff", "staleOverdueUnknown" })
        {
            Assert.Contains("dtekNoPower</b><span>dtekReturnUnknown</span><span class=\"dside\">dtekBatteryTo", Html(k, "pill"), StringComparison.Ordinal);
            Assert.Contains("dtekStaleWhy", Html(k, "body"), StringComparison.Ordinal);
            Assert.Equal("dtekStale chip warn", Html(k, "chip"));
        }
        Assert.Contains("dtekOldNext{\"a\":\"18:00\",\"b\":\"20:00\"}", Html("staleOn", "pill"), StringComparison.Ordinal);
        Assert.Contains("dtekOldNoCuts", Html("staleOver", "pill"), StringComparison.Ordinal);
        Assert.Contains("dtekOldNext{\"a\":\"10:00\",\"b\":\"14:00\"}", Html("staleBackEarly", "pill"), StringComparison.Ordinal);
        // an emergency takes the banner, so the line above the grid says that the schedule has no such queue
        Assert.Contains("dtekQueueNotInSchedule", Html("emergencyGone", "grid"), StringComparison.Ordinal);
        // the source cannot tell whether a fresh schedule holds: not called old, and nothing of it promised
        Assert.Contains("dtekNoPower</b><span>dtekReturnUnknown</span><span class=\"dside\">dtekBatteryTo", Html("maybeOff", "pill"), StringComparison.Ordinal);
        Assert.Contains("dtekPlanNext{\"a\":\"18:00\",\"b\":\"20:00\"}", Html("maybeOn", "pill"), StringComparison.Ordinal);
        foreach (string k in new[] { "maybeOff", "maybeOn" })
        {
            Assert.Equal("dtekMayNotHold chip warn", Html(k, "chip"));
            Assert.Contains("dtekMayNotHoldWhy", Html(k, "body"), StringComparison.Ordinal);
            Assert.DoesNotContain("dtekStaleWhy", Html(k, "body"), StringComparison.Ordinal);
        }
    }

    // The grid never leaves the card: not with a plan out of force, and with no plan at all the cells keep what happened.
    [Fact]
    public void RenderDtek_EmergencyOrNoSchedule_TheGridStaysWithWhatHappened()
    {
        var r = RunDtek("""
            const day0 = Date.UTC(2026, 10, 26, 22, 0), hist = [];
            for (let m = 0; m < 720; m += 1) hist.push({ at: new Date(day0 + m * 60000).toISOString(), soc: 50, mains: m < 660 });
            const gone = { state: 'none', nextStart: null, nextEnd: null, return: null, windows: [] };
            const card = (o) => { const p = paint(Object.assign(W(), o), false, hist); return p.dtekGrid.html; };
            console.log(JSON.stringify({ emergency: card({ emergency: true, return: null }), emergencyNoPlan: card({ ...gone, emergency: true }), none: card(gone),
              missing: card({ nextStart: null, nextEnd: null, windows: [{ queue: 'GPV1.1', today: '', tomorrow: '', intervals: [] }] }), ok: card({}) }));
            """);
        foreach (var c in r.EnumerateObject())
        {
            string html = c.Value.GetString()!;
            Assert.Equal(24, Regex.Count(html, "<div class=\"c[ \"]"));
            // the hours from midnight to noon, 27.11.2026 12:00 Kyiv
            Assert.Equal(11, Regex.Count(html, "<i class=\"fact on\" style=\"clip-path:inset\\(0 0.00% 0 0.00%\\)\"></i>"));
            Assert.Equal(1, Regex.Count(html, "<i class=\"fact off\" style=\"clip-path:inset\\(0 0.00% 0 0.00%\\)\"></i>"));
            bool plan = c.Name is "emergency" or "ok";
            Assert.Equal(plan, html.Contains("legendPlanned", StringComparison.Ordinal));
            Assert.Equal(plan ? 6 : 0, Regex.Count(html, "<div class=\"c off"));   // 10-14 and 18-20
        }
    }

    // A cut from 01:00 to 02:00 stands in the cell 01-02 on a day of 25 hours, of 23 and of 24.
    [Theory]
    [InlineData(2027, 10, 31, "+03:00", 8)]
    [InlineData(2027, 3, 28, "+02:00", 7)]
    [InlineData(2027, 1, 15, "+02:00", 8)]
    public void RenderDtek_ClockChangeDay_WhatHappenedStandsInItsHour(int year, int month, int day, string offset, int nowUtcHour)
    {
        string date = $"{day:00}.{month:00}.{year}", iso = $"{year}-{month:00}-{day:00}";
        var r = RunDtek($$"""
            NOW = Date.UTC({{year}}, {{month - 1}}, {{day}}, {{nowUtcHour}}, 0);
            const day0 = Date.parse('{{iso}}T00:00:00{{offset}}'), hist = [];
            for (let at = day0; at < NOW; at += 60000) hist.push({ at: new Date(at).toISOString(), soc: 50, mains: !(at >= day0 + 3600000 && at < day0 + 7200000) });
            const p = paint(Object.assign(W(), { state: 'none', nextStart: null, nextEnd: null, windows: [], today: '{{date}}', tomorrow: '01.01.2028' }), true, hist);
            console.log(JSON.stringify(p.dtekGrid.html.split('<div class="c').slice(1).map((c, h) => (c.includes('fact off') ? h : -1)).filter((h) => h >= 0)));
            """);
        Assert.Equal("[1]", r.GetRawText());
    }

    // A history row whose mains is null (a cloud point that cannot tell) is no data, not "power was off".
    [Fact]
    public void FactMinutes_UnknownMains_IsNoData()
    {
        string page = PageI18nTests.Page().Replace("\r\n", "\n", StringComparison.Ordinal);
        string script = PageI18nTests.FunctionText(page, "factMinutes") + "\n" + """
            const day0 = Date.UTC(2026, 11, 20, 22, 0), at = (min) => new Date(day0 + min * 60000).toISOString();
            const rows = [{ at: at(0), soc: 100, mains: null }, { at: at(5), soc: 100, mains: true }, { at: at(10), soc: 100, mains: false }];
            console.log(JSON.stringify(factMinutes(rows, (ms) => Math.floor((ms - day0) / 60000), 12)));
            """;
        var m = JsonElement.Parse(PageI18nTests.RunScript(script, "Europe/Kyiv")).EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Equal(["nd", "nd", "nd", "nd", "nd", "on", "on", "on", "on", "on", "off", "nd"], m);
    }

    // The site itself gave an end of the running outage: that is told, and never "not known" beside it.
    [Fact]
    public void RenderDtek_SiteGivesTheEndDuringAnEmergency_SaysItAndNotUnknown()
    {
        var r = RunDtek("""
            const w = (o) => paint(Object.assign(W(), { return: '2026-11-27T15:30:00+02:00', batteryLasts: 'yes', socAtReturn: 17 }, o), false).dtekPill.html;
            console.log(JSON.stringify([w({ emergency: true }), w({ state: 'stale' })]));
            """);
        foreach (var pill in r.EnumerateArray())
        {
            Assert.Contains("forecastLasts{\"at\":\"15:30\",\"p\":17}", pill.GetString()!, StringComparison.Ordinal);
            Assert.DoesNotContain("dtekReturnUnknown", pill.GetString()!, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Dictionaries_EverySourceCode_HasAValueWordInBothLanguages()
    {
        var (en, uk) = PageI18nTests.Dictionaries(PageI18nTests.Page().Replace("\r\n", "\n", StringComparison.Ordinal));
        foreach (string k in new[] { "v_dataset", "v_endpoint", "v_site" }) Assert.True(en.Contains(k) && uk.Contains(k), k);
    }

    [Fact]
    public void Banner_follows_the_station_reading_over_the_plan_and_keeps_the_lasts_chip()
    {
        var r = RunDtek("""
            const later = () => Object.assign(W(), { nextStart: '2026-11-27T18:00:00+02:00', nextEnd: '2026-11-27T20:00:00+02:00', return: null, batteryLasts: null });
            console.log(JSON.stringify({
              backEarly: paint(W(), true).dtekPill.html,
              unplanned: paint(Object.assign(later(), { return: '2026-11-27T15:00:00+02:00', batteryLasts: 'no' }), false).dtekPill.html,
              plannedOff: paint(W(), false).dtekPill.html,
              plannedUnknown: paint(W(), null).dtekPill.html,
              onUntil: paint(later(), true).dtekPill.html }));
            """);
        string backEarly = r.GetProperty("backEarly").GetString()!, unplanned = r.GetProperty("unplanned").GetString()!;
        string onUntil = r.GetProperty("onUntil").GetString()!;
        // mains on during a planned window: power is back early, until when the plan said; no lasts chip
        Assert.Contains("class=\"dban ok\"", backEarly, StringComparison.Ordinal);
        Assert.Contains("dtekBackEarly", backEarly, StringComparison.Ordinal);
        Assert.Contains("dtekPlannedUntil{\"at\":\"14:00\"}", backEarly, StringComparison.Ordinal);
        Assert.DoesNotContain("lastsYes", backEarly, StringComparison.Ordinal);
        // mains off outside every window: an outage the schedule does not have, with the lasts chip
        Assert.Contains("class=\"dban off\"", unplanned, StringComparison.Ordinal);
        Assert.Contains("dtekUnplanned", unplanned, StringComparison.Ordinal);
        Assert.Contains("<span class=\"chip bad\"><i></i><span>lastsNo</span></span>", unplanned, StringComparison.Ordinal);
        // the planned window: from-to and the chip, whether mains reads off or is unknown
        foreach (string off in new[] { r.GetProperty("plannedOff").GetString()!, r.GetProperty("plannedUnknown").GetString()! })
        {
            Assert.Contains("dtekBannerOff", off, StringComparison.Ordinal);
            Assert.Contains("dtekFromTo{\"a\":\"10:00\",\"b\":\"14:00\"}", off, StringComparison.Ordinal);
            Assert.Contains("<span class=\"chip ok\"><i></i><span>lastsYes</span></span>", off, StringComparison.Ordinal);
        }
        // power on before the next window
        Assert.Contains("dtekOnUntil{\"at\":\"18:00\"}", onUntil, StringComparison.Ordinal);
        Assert.Contains("dtekCutUntil{\"b\":\"20:00\"}", onUntil, StringComparison.Ordinal);
    }

    // 12:10 Kyiv after the 10:00-12:00 window, mains still off: the server's next window is 18:00, the cut is the planned one running late
    [Fact]
    public void Banner_OverdueCut_SaysThePlannedOutageIsLateNotUnplanned()
    {
        var r = RunDtek("""
            const w = Object.assign(W(), { nextStart: '2026-11-27T18:00:00+02:00', nextEnd: '2026-11-27T20:00:00+02:00', return: null, batteryLasts: 'yes',
              overdue: true, overdueMin: 10, plannedReturn: '2026-11-27T11:50:00+02:00' });
            console.log(JSON.stringify({ off: paint(w, false).dtekPill.html, none: paint(Object.assign({}, w, { state: 'none' }), false).dtekPill.html }));
            """);
        foreach (string k in new[] { "off", "none" })
        {
            string html = r.GetProperty(k).GetString()!;
            Assert.DoesNotContain("dtekUnplanned", html, StringComparison.Ordinal);
            Assert.Contains("class=\"dban off\"", html, StringComparison.Ordinal);
            Assert.Contains("overdueBy{\"n\":10}", html, StringComparison.Ordinal);
            Assert.Contains("lastsYes", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Banner_NoScheduleKnownAndMainsOff_ClaimsNoUnplannedOutage()
    {
        var r = RunDtek("""
            const w = Object.assign(W(), { state: 'none', nextStart: null, nextEnd: null, return: null, batteryLasts: null, windows: [] });
            console.log(JSON.stringify({ off: paint(w, false).dtekPill.html }));
            """);
        Assert.DoesNotContain("dtekUnplanned", r.GetProperty("off").GetString()!, StringComparison.Ordinal);
    }
}
