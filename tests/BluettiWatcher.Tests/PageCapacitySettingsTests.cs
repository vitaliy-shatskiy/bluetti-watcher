using System.Text.Json;

namespace BluettiWatcher.Tests;

/// <summary>
/// Battery capacity settings on the page, run in Jint over the page's own block and over show() when capacityWh is null.
/// </summary>
public sealed class PageCapacitySettingsTests
{
    private const string Start = "// --- battery capacity ---";
    private const string End = "// --- end of battery capacity ---";

    private static string Block(string page)
    {
        int a = page.IndexOf(Start, StringComparison.Ordinal), b = page.IndexOf(End, StringComparison.Ordinal);
        Assert.True(a >= 0 && b > a, "the battery capacity block is not where the test reads it");
        return page[a..b];
    }

    private static string OsHelpers(string page)
    {
        string p = page.Replace("\r\n", "\n", StringComparison.Ordinal);
        return PageI18nTests.FunctionText(p, "osWrite") + "\n" + PageI18nTests.FunctionText(p, "osRefusal");
    }

    /// <summary>The capacity block over a recording DOM and fetch; `answers` is a queue of { status, body } or { fail: true }.</summary>
    private static JsonElement Run(string test, string initialBody = "{ capacityWh: null, effectiveCapacityWh: 1024, source: 'model', modelCapacityWh: 1024 }", int initialStatus = 200)
    {
        string page = PageI18nTests.Page().Replace("\r\n", "\n", StringComparison.Ordinal);
        string script = $$"""
            const els = {};
            const $ = (id) => els[id] || (els[id] = { id, hidden: id === 'setMore' || id === 'capForm', innerHTML: '', textContent: '', className: '', value: '', placeholder: '', disabled: false, readOnly: false, attrs: {},
              setAttribute(k, v) { this.attrs[k] = String(v); }, removeAttribute(k) { delete this.attrs[k]; }, getAttribute(k) { return k in this.attrs ? this.attrs[k] : null; } });
            const langListeners = [];
            var document = {
              hidden: false,
              activeElement: null,
              querySelectorAll: (sel) => sel === '#langSel' ? [{ addEventListener: (ev, fn) => { if (ev === 'change') langListeners.push(fn); } }] : [],
              addEventListener() {},
            };
            const KWH_FROM = 10000;
            const fmt = (n, d = 1) => Number(n).toFixed(d);
            let lang = 'en';
            const t = (k, p) => {
              if (k === 'uWh') return lang === 'uk' ? 'Вт·год' : 'Wh';
              if (k === 'uKWh') return lang === 'uk' ? 'кВт·год' : 'kWh';
              return (lang === 'uk' ? 'uk:' : '') + (p ? k + JSON.stringify(p) : k);
            };
            const uWh = (n) => (n >= KWH_FROM ? `${fmt(n / 1000, 1)} ${t('uKWh')}` : `${n} ${t('uWh')}`);
            const KEYS = ['err_capacity_range', 'err_capacity_save'];
            const has = (k) => KEYS.includes(k);
            var mpMsg = null;
            const loadCalls = []; function load(force) { loadCalls.push(!!force); return Promise.resolve(); }
            const calls = []; let answers = [];
            function fetch(url, o) {
              o = o || {};
              calls.push({ url, method: o.method || 'GET', station: (o.headers || {})['X-Station'] || null, body: o.body === undefined ? null : o.body });
              const a = answers.shift();
              if (!a) return Promise.reject(new Error('no answer queued for ' + url));
              if (a.fail) return Promise.reject(new TypeError('Failed to fetch'));
              return Promise.resolve({ ok: a.status < 300, status: a.status, json: () => (a.body === undefined ? Promise.reject(new SyntaxError('no body')) : Promise.resolve(JSON.parse(JSON.stringify(a.body)))) });
            }
            const view = (o) => Object.assign({ capacityWh: null, effectiveCapacityWh: 1024, source: 'model', modelCapacityWh: 1024 }, o);
            const msg = () => ({ text: $('setMsg').textContent, kind: $('setMsg').className, hidden: $('setMsg').hidden });
            const switchLang = (l) => { lang = l; for (const fn of langListeners) fn(); };
            answers = [{ status: {{initialStatus}}, body: {{initialBody}} }];
            """ + "\n" + OsHelpers(page) + "\n" + Block(page) + "\n" + test;
        return JsonElement.Parse(PageI18nTests.RunScript(script));
    }

    [Fact]
    public void Settings_card_holds_setMore_with_capacity_and_outage_forms()
    {
        string page = PageI18nTests.Page();
        int card = page.IndexOf("id=\"setCard\"", StringComparison.Ordinal), cardEnd = page.IndexOf("<!-- Reading source", card, StringComparison.Ordinal);
        Assert.True(card >= 0 && cardEnd > card);
        string set = page[card..cardEnd];
        int moreAt = set.IndexOf("<details id=\"setMore\" class=\"ofm\" hidden>", StringComparison.Ordinal);
        int capAt = set.IndexOf("<form id=\"capForm\" novalidate hidden>", StringComparison.Ordinal);
        int outAt = set.IndexOf("<form id=\"outageForm\" novalidate hidden>", StringComparison.Ordinal);
        Assert.True(moreAt >= 0 && capAt > moreAt && outAt > capAt, "setMore must wrap capForm followed by outageForm");
        Assert.Contains("<label for=\"capWh\" data-i18n=\"capWhLabel\"></label>", set, StringComparison.Ordinal);
        Assert.Contains("<input id=\"capWh\" type=\"text\" inputmode=\"numeric\" autocomplete=\"off\" spellcheck=\"false\" aria-describedby=\"setMsg\">", set, StringComparison.Ordinal);
        Assert.Contains("<button class=\"b\" id=\"capSave\" data-i18n=\"capWhSave\"></button>", set, StringComparison.Ordinal);

        // every key exists in both EN and UK
        var (en, uk) = PageI18nTests.Dictionaries(page.Replace("\r\n", "\n", StringComparison.Ordinal));
        foreach (string k in new[] { "capWhLabel", "capWhSave", "capWhNotSet", "capSaving", "capSaved", "capCleared", "capTryAgain", "capNotSaved", "err_capacity_range", "err_capacity_save" })
            Assert.True(en.Contains(k) && uk.Contains(k), k);
    }

    [Fact]
    public void CapLoad_ShowsModelDefaultUnknownOverrideAnd404()
    {
        var model = Run("""
            (async () => {
              await capReady;
              console.log(JSON.stringify({
                more: !$('setMore').hidden,
                form: !$('capForm').hidden,
                value: $('capWh').value,
                placeholder: $('capWh').placeholder,
              }));
            })();
            """);
        Assert.True(model.GetProperty("more").GetBoolean());
        Assert.True(model.GetProperty("form").GetBoolean());
        Assert.Equal("", model.GetProperty("value").GetString());
        Assert.Equal("1024 Wh", model.GetProperty("placeholder").GetString());

        var unknown = Run("""
            (async () => {
              await capReady;
              console.log(JSON.stringify({
                more: !$('setMore').hidden,
                form: !$('capForm').hidden,
                value: $('capWh').value,
                placeholder: $('capWh').placeholder,
              }));
            })();
            """, initialBody: "{ capacityWh: null, effectiveCapacityWh: null, source: 'unknown', modelCapacityWh: null }");
        Assert.True(unknown.GetProperty("form").GetBoolean());
        Assert.Equal("", unknown.GetProperty("value").GetString());
        Assert.Equal("capWhNotSet", unknown.GetProperty("placeholder").GetString());

        var overridden = Run("""
            (async () => {
              await capReady;
              console.log(JSON.stringify({
                value: $('capWh').value,
                placeholder: $('capWh').placeholder,
              }));
            })();
            """, initialBody: "{ capacityWh: 2048, effectiveCapacityWh: 2048, source: 'page', modelCapacityWh: 1024 }");
        Assert.Equal("2048", overridden.GetProperty("value").GetString());
        Assert.Equal("2048 Wh", overridden.GetProperty("placeholder").GetString());

        var missing = Run("""
            (async () => {
              await capReady;
              console.log(JSON.stringify({ form: !$('capForm').hidden, more: !$('setMore').hidden }));
            })();
            """, initialBody: "undefined", initialStatus: 404);
        Assert.False(missing.GetProperty("form").GetBoolean());
        Assert.False(missing.GetProperty("more").GetBoolean());
    }

    [Fact]
    public void CapSave_SavesClearsGuardsDoubleClickAndRefreshes()
    {
        var r = Run("""
            (async () => {
              await capReady;
              const out = {};
              // save trimmed integer with busy/double-click guard
              $('capWh').value = '  2048  ';
              answers.push({ status: 200, body: view({ capacityWh: 2048, effectiveCapacityWh: 2048, source: 'page' }) });
              const p1 = capSave();
              out.during = { ...msg(), disabled: $('capSave').disabled, readOnly: $('capWh').readOnly };
              const p2 = capSave();
              await p1; await p2;
              out.saved = { ...msg(), value: $('capWh').value, placeholder: $('capWh').placeholder, disabled: $('capSave').disabled, readOnly: $('capWh').readOnly, loads: loadCalls.slice() };
              // clear back to default
              $('capWh').value = '   ';
              answers.push({ status: 200, body: view({ capacityWh: null, effectiveCapacityWh: 1024, source: 'model' }) });
              await capSave();
              out.cleared = { ...msg(), value: $('capWh').value, placeholder: $('capWh').placeholder, loads: loadCalls.slice() };
              out.puts = calls.filter((c) => c.method === 'PUT').map((c) => [c.url, c.station, c.body]);
              console.log(JSON.stringify(out));
            })();
            """);

        var during = r.GetProperty("during");
        Assert.Equal("capSaving", during.GetProperty("text").GetString());
        Assert.True(during.GetProperty("disabled").GetBoolean());
        Assert.True(during.GetProperty("readOnly").GetBoolean());

        var saved = r.GetProperty("saved");
        Assert.Equal("capSaved", saved.GetProperty("text").GetString());
        Assert.Equal("msg ok", saved.GetProperty("kind").GetString());
        Assert.False(saved.GetProperty("hidden").GetBoolean());
        Assert.Equal("2048", saved.GetProperty("value").GetString());
        Assert.Equal("2048 Wh", saved.GetProperty("placeholder").GetString());
        Assert.False(saved.GetProperty("disabled").GetBoolean());
        Assert.False(saved.GetProperty("readOnly").GetBoolean());
        Assert.Equal("[true]", saved.GetProperty("loads").GetRawText());

        var cleared = r.GetProperty("cleared");
        Assert.Equal("capCleared", cleared.GetProperty("text").GetString());
        Assert.Equal("msg ok", cleared.GetProperty("kind").GetString());
        Assert.Equal("", cleared.GetProperty("value").GetString());
        Assert.Equal("1024 Wh", cleared.GetProperty("placeholder").GetString());
        Assert.Equal("[true,true]", cleared.GetProperty("loads").GetRawText());

        var puts = r.GetProperty("puts").EnumerateArray().ToList();
        Assert.Equal(2, puts.Count);
        Assert.All(puts, p => Assert.Equal("/api/settings/capacity", p[0].GetString()));
        Assert.All(puts, p => Assert.Equal("1", p[1].GetString()));
        Assert.Equal("""{"capacityWh":2048}""", puts[0][2].GetString());
        Assert.Equal("""{"capacityWh":null}""", puts[1][2].GetString());
    }

    [Fact]
    public void CapSave_RejectsInvalidValuesClientSideWithoutSendingPut()
    {
        var r = Run("""
            (async () => {
              await capReady;
              const bad = ['abc', '1024.5', '-10', '1e3', '0', '49', '100001'];
              const results = [];
              for (const v of bad) {
                $('capWh').value = v;
                await capSave();
                results.push({ v, kept: $('capWh').value, ...msg() });
              }
              console.log(JSON.stringify({ results, puts: calls.filter((c) => c.method === 'PUT').length, loads: loadCalls.length }));
            })();
            """);
        Assert.Equal(0, r.GetProperty("puts").GetInt32());
        Assert.Equal(0, r.GetProperty("loads").GetInt32());
        foreach (var item in r.GetProperty("results").EnumerateArray())
        {
            Assert.Equal(item.GetProperty("v").GetString(), item.GetProperty("kept").GetString());
            Assert.Equal("err_capacity_range", item.GetProperty("text").GetString());
            Assert.Equal("msg bad", item.GetProperty("kind").GetString());
            Assert.False(item.GetProperty("hidden").GetBoolean());
        }
    }

    [Fact]
    public void CapSave_TranslatesServerRefusalsAndHandlesSharedMessageLine()
    {
        var r = Run("""
            (async () => {
              await capReady;
              const save = async (value, answer) => {
                $('capWh').value = value;
                answers.push(answer);
                await capSave();
                return { ...msg(), kept: $('capWh').value, disabled: $('capSave').disabled };
              };
              const out = {
                range400: await save('2048', { status: 400, body: { code: 'capacity-range', text: 'range' } }),
                save500: await save('2048', { status: 500, body: { code: 'capacity-save', text: 'disk' } }),
                down503: await save('2048', { status: 503 }),
                network: await save('2048', { fail: true }),
                refused403: await save('2048', { status: 403 }),
              };
              // language switch re-renders placeholder and active capMsg
              switchLang('uk');
              out.langUk = { text: msg().text, placeholder: $('capWh').placeholder };
              // unknown effectiveCapacityWh translates capWhNotSet on language switch too
              capView = { capacityWh: null, effectiveCapacityWh: null, source: 'unknown', modelCapacityWh: null };
              switchLang('uk');
              out.langUkNotSet = $('capWh').placeholder;
              // another panel write takes over mpMsg; subsequent language switch must not overwrite it
              mpMsg = { kind: 'ok', text: 'other panel', set: true };
              $('setMsg').textContent = 'other panel';
              switchLang('en');
              out.takenOver = msg().text;
              console.log(JSON.stringify(out));
            })();
            """);
        foreach (var (k, expected) in new[]
        {
            ("range400", "err_capacity_range"),
            ("save500", "err_capacity_save"),
            ("down503", "capTryAgain"),
            ("network", "capTryAgain"),
            ("refused403", "capNotSaved"),
        })
        {
            var c = r.GetProperty(k);
            Assert.Equal(expected, c.GetProperty("text").GetString());
            Assert.Equal("msg bad", c.GetProperty("kind").GetString());
            Assert.Equal("2048", c.GetProperty("kept").GetString());
            Assert.False(c.GetProperty("disabled").GetBoolean());
        }
        Assert.Equal("uk:capNotSaved", r.GetProperty("langUk").GetProperty("text").GetString());
        Assert.Equal("1024 Вт·год", r.GetProperty("langUk").GetProperty("placeholder").GetString());
        Assert.Equal("uk:capWhNotSet", r.GetProperty("langUkNotSet").GetString());
        Assert.Equal("other panel", r.GetProperty("takenOver").GetString());
    }

    [Fact]
    public void Show_WithNullCapacity_HidesRingWhAndOmitsCyclesWithoutNaNOrInfinity()
    {
        string test = """
            const now0 = Date.now();
            lastRows = [{ at: new Date(now0 - 30000).toISOString(), soc: 40, outAc: 100, outDc: 0, inAc: 0, inDc: 0, mains: true, volt: 230, hz: 50 }];
            lastNow = { type: 'UNKNOWN', capacityWh: null, thresholds: { stopAt: 10, emergencyAt: 20, warnAt: 15, hibernateAt: 5 }, notes: [], note: '', dtekWatcher: { state: 'off', notes: [] } };
            const many = []; for (let i = 0; i < 80; i++) many.push({ t: now0 - 100 * 3600000 + i * 900000, soc: 50 - (i % 4), load: 150, inp: 0, mains: i % 4 > 1, volt: 230, hz: 50 });
            longCache[720] = { at: now0, gap: 2700000, rows: many }; longCache[168] = { at: now0, gap: 900000, rows: many };
            show();
            const kpis = String($('battKpis').innerHTML);
            console.log(JSON.stringify({
              wh: $('wh').textContent,
              kpis,
              hasGiven: kpis.includes(I18N.en.kGiven),
              hasCycles: kpis.includes('cycle'),
              hasInfinity: kpis.includes('Infinity') || String($('wh').textContent).includes('Infinity'),
              hasNaN: kpis.includes('NaN') || String($('wh').textContent).includes('NaN'),
            }));
            """;
        var r = JsonElement.Parse(PageI18nTests.RunScript(PageI18nTests.WholePage(PageI18nTests.Page(), test)));
        Assert.Equal("", r.GetProperty("wh").GetString());
        Assert.True(r.GetProperty("hasGiven").GetBoolean());
        Assert.False(r.GetProperty("hasCycles").GetBoolean());
        Assert.False(r.GetProperty("hasInfinity").GetBoolean());
        Assert.False(r.GetProperty("hasNaN").GetBoolean());
    }
}
