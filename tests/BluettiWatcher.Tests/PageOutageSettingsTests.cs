using System.Globalization;
using System.Text.Json;
using BluettiWatcher.DtekWatcher;

namespace BluettiWatcher.Tests;

/// <summary>
/// The schedule source on the page, run in Jint over the page's own block: the URL field in the Settings card (shown with the
/// module on or off) and the schedule card's refresh button, which stays working until the service's triedAt moves.
/// </summary>
public sealed class PageOutageSettingsTests
{
    private const string Start = "// --- outage schedule source ---";
    private const string End = "// --- end of the outage schedule source ---";

    private static string Block(string page)
    {
        int a = page.IndexOf(Start, StringComparison.Ordinal), b = page.IndexOf(End, StringComparison.Ordinal);
        Assert.True(a >= 0 && b > a, "the outage schedule source block is not where the test reads it");
        return page[a..b];
    }

    /// <summary>The block over a recording DOM and fetch; `answers` is a queue of { status, body } or { fail: true }.</summary>
    private static JsonElement Run(string test)
    {
        string page = PageI18nTests.Page().Replace("\r\n", "\n", StringComparison.Ordinal);
        string script = $$"""
            const els = {};
            const $ = (id) => els[id] || (els[id] = { id, hidden: id === 'setCard' || id === 'outageForm', innerHTML: '', textContent: '', className: '', value: '', placeholder: '', disabled: false, readOnly: false, attrs: {},
              setAttribute(k, v) { this.attrs[k] = String(v); }, removeAttribute(k) { delete this.attrs[k]; }, getAttribute(k) { return k in this.attrs ? this.attrs[k] : null; } });
            var document = { hidden: false, activeElement: null, querySelectorAll: () => [], addEventListener() {} };
            const t = (k, p) => (p ? k + JSON.stringify(p) : k);
            const KEYS = ['err_outage_url_https', 'err_outage_url_host', 'err_outage_url_long', 'err_outage_url_save'];
            const has = (k) => KEYS.includes(k), val = (c) => String(c ?? '');
            var mpMsg = null, lang = 'en', lastNow = null;
            let loads = 0; function load() { loads++; return Promise.resolve(); }
            function setTimeout(f) { Promise.resolve().then(f); return 0; }
            function clearTimeout() {}
            const calls = []; let answers = [];
            function fetch(url, o) {
              o = o || {};
              calls.push({ url, method: o.method || 'GET', station: (o.headers || {})['X-Station'] || null, body: o.body === undefined ? null : o.body });
              const a = answers.shift();
              if (!a) return Promise.reject(new Error('no answer queued for ' + url));
              if (a.fail) return Promise.reject(new TypeError('Failed to fetch'));
              return Promise.resolve({ ok: a.status < 300, status: a.status, json: () => (a.body === undefined ? Promise.reject(new SyntaxError('no body')) : Promise.resolve(JSON.parse(JSON.stringify(a.body)))) });
            }
            const view = (o) => Object.assign({ url: '', effectiveUrl: 'https://config.example/schedule.json', enabled: false, triedAt: null, error: null }, o);
            const msg = () => ({ text: $('setMsg').textContent, kind: $('setMsg').className, hidden: $('setMsg').hidden });
            answers = [{ status: 200, body: view({}) }];
            """ + "\n" + Block(page) + "\n" + test;
        return JsonElement.Parse(PageI18nTests.RunScript(script));
    }

    [Fact]
    public void Settings_card_holds_the_url_field_with_translated_refusals()
    {
        // markup: a labelled field and Save inside the Settings card
        string page = PageI18nTests.Page();
        int card = page.IndexOf("id=\"setCard\"", StringComparison.Ordinal), cardEnd = page.IndexOf("<!-- Reading source", card, StringComparison.Ordinal);
        string set = page[card..cardEnd];
        Assert.Contains("<label for=\"outageUrl\" data-i18n=\"outageUrlLabel\"></label>", set, StringComparison.Ordinal);
        Assert.Contains("<input id=\"outageUrl\" type=\"url\"", set, StringComparison.Ordinal);
        Assert.Contains("<button class=\"b\" id=\"outageSave\" data-i18n=\"outageUrlSave\"></button>", set, StringComparison.Ordinal);

        var r = Run("""
            (async () => {
              await osReady;
              const out = { loaded: { card: !$('setCard').hidden, form: !$('outageForm').hidden, value: $('outageUrl').value, placeholder: $('outageUrl').placeholder } };
              const save = async (value, answer, ...reads) => {
                $('outageUrl').value = value; answers.push(answer, ...reads);
                const p = osSave(); const during = { ...msg(), disabled: $('outageSave').disabled };
                const again = osSave();   // a second press while one is out sends nothing
                await p; await again;
                return { during, after: msg(), disabled: $('outageSave').disabled, value: $('outageUrl').value };
              };
              out.https = await save('http://x.example/a', { status: 400, body: { code: 'outage-url-https', text: 'must be https' } });
              out.host = await save('https://localhost/a', { status: 400, body: { code: 'outage-url-host', text: 'host' } });
              out.long = await save('https://x.example/' + 'a'.repeat(2100), { status: 400, body: { code: 'outage-url-long', text: 'long' } });
              out.saveFailed = await save('https://x.example/a', { status: 500, body: { code: 'outage-url-save', text: 'disk' } });
              out.down5xx = await save('https://x.example/a', { status: 503 });
              out.network = await save('https://x.example/a', { fail: true });
              out.refused = await save('https://x.example/a', { status: 403 });
              out.saved = await save('  https://be-svitlo.example/q?queue=4.1  ', { status: 200, body: view({ url: 'https://be-svitlo.example/q?queue=4.1', effectiveUrl: 'https://be-svitlo.example/q?queue=4.1', enabled: true }) },
                { status: 200, body: view({ url: 'https://be-svitlo.example/q?queue=4.1', effectiveUrl: 'https://be-svitlo.example/q?queue=4.1', enabled: true, triedAt: '2026-11-27T15:00:00+02:00', error: '' }) });
              out.cleared = await save('', { status: 200, body: view({}) });
              out.puts = calls.filter((c) => c.method === 'PUT').map((c) => [c.url, c.station, c.body]);
              out.mpMsg = mpMsg;
              console.log(JSON.stringify(out));
            })();
            """);
        var loaded = r.GetProperty("loaded");
        Assert.True(loaded.GetProperty("card").GetBoolean());   // shown with the module off
        Assert.True(loaded.GetProperty("form").GetBoolean());
        Assert.Equal("", loaded.GetProperty("value").GetString());
        Assert.Equal("https://config.example/schedule.json", loaded.GetProperty("placeholder").GetString());
        // working at once, then each refusal in its own words; "try again" only for no answer or a 5xx without a code
        foreach (var (k, text, kind) in new[]
        {
            ("https", "err_outage_url_https", "bad"), ("host", "err_outage_url_host", "bad"), ("long", "err_outage_url_long", "bad"),
            ("saveFailed", "err_outage_url_save", "bad"), ("down5xx", "outageTryAgain", "bad"), ("network", "outageTryAgain", "bad"),
            ("refused", "outageNotSaved", "bad"), ("saved", "outageSaved", "ok"), ("cleared", "outageCleared", "ok"),
        })
        {
            var c = r.GetProperty(k);
            Assert.Equal("outageSaving", c.GetProperty("during").GetProperty("text").GetString());
            Assert.True(c.GetProperty("during").GetProperty("disabled").GetBoolean(), k);
            Assert.Equal(text, c.GetProperty("after").GetProperty("text").GetString());
            Assert.Equal("msg " + kind, c.GetProperty("after").GetProperty("kind").GetString());
            Assert.False(c.GetProperty("after").GetProperty("hidden").GetBoolean());
            Assert.False(c.GetProperty("disabled").GetBoolean(), k);
        }
        Assert.Equal("http://x.example/a", r.GetProperty("https").GetProperty("value").GetString());   // a refused value stays to be fixed
        Assert.Equal("https://be-svitlo.example/q?queue=4.1", r.GetProperty("saved").GetProperty("value").GetString());
        var puts = r.GetProperty("puts").EnumerateArray().ToList();
        Assert.Equal(9, puts.Count);
        Assert.All(puts, p => Assert.Equal("/api/settings/outage-schedule", p[0].GetString()));
        Assert.All(puts, p => Assert.Equal("1", p[1].GetString()));
        Assert.Equal("{\"url\":\"https://be-svitlo.example/q?queue=4.1\"}", puts[7][2].GetString());
        Assert.Equal("{\"url\":\"\"}", puts[8][2].GetString());
        // the panel's repaint keeps the line: it is the shared settings message
        Assert.Equal("outageCleared", r.GetProperty("mpMsg").GetProperty("text").GetString());
        // every refusal code has its text in both languages
        var (en, uk) = PageI18nTests.Dictionaries(page.Replace("\r\n", "\n", StringComparison.Ordinal));
        foreach (string k in new[] { "err_outage_url_https", "err_outage_url_host", "err_outage_url_long", "err_outage_url_save", "outageUrlLabel", "outageUrlSave", "outageSaving", "outageSaved", "outageCleared", "outageTryAgain", "outageNotSaved" })
            Assert.True(en.Contains(k) && uk.Contains(k), k);
    }

    [Fact]
    public void Refresh_button_shows_working_until_tried_at_moves_then_done_or_failed()
    {
        string page = PageI18nTests.Page();
        Assert.Contains("<button type=\"button\" class=\"ib\" id=\"dtekRefresh\" hidden data-i18n-aria=\"outageRefresh\" data-i18n-title=\"outageRefresh\"></button>", page, StringComparison.Ordinal);
        var r = Run("""
            (async () => {
              await osReady;
              const state = () => ({ text: $('dtekRefreshMsg').textContent, kind: $('dtekRefreshMsg').className, disabled: $('dtekRefresh').disabled, busy: $('dtekRefresh').getAttribute('aria-busy'), hidden: $('dtekRefresh').hidden });
              const out = { shown: state() };
              const T1 = '2026-11-27T15:00:00+02:00', T2 = '2026-11-27T15:31:00+02:00', T3 = '2026-11-27T15:40:00+02:00';
              // done: the GET before, the POST, two answers with the old triedAt, then a moved one without an error
              answers.push({ status: 200, body: view({ triedAt: T1, enabled: true }) }, { status: 202, body: { accepted: true } },
                { status: 200, body: view({ triedAt: T1, enabled: true }) }, { status: 200, body: view({ triedAt: T1, enabled: true }) }, { status: 200, body: view({ triedAt: T2, enabled: true }) });
              let p = osRefreshNow(); out.working = state(); const second = osRefreshNow(); await p; await second;
              out.done = state(); out.posts = calls.filter((c) => c.method === 'POST').map((c) => [c.url, c.station]); out.loads = loads;
              // the address answered, the schedule is still the stale one: no green "checked"
              answers.push({ status: 200, body: view({ triedAt: T1, enabled: true }) }, { status: 202, body: { accepted: true } }, { status: 200, body: view({ triedAt: T2, enabled: true }) });
              const realLoad = load, stale = (at) => ({ dtekWatcher: { state: 'stale', collectedAt: at, update: '' } });
              lastNow = stale(T1); load = () => { lastNow = stale(T1); return Promise.resolve(); };
              await osRefreshNow(); out.old = state();
              // a newer schedule came, old too: never "no newer one"
              answers.push({ status: 200, body: view({ triedAt: T1, enabled: true }) }, { status: 202, body: { accepted: true } }, { status: 200, body: view({ triedAt: T2, enabled: true }) });
              load = () => { lastNow = stale(T2); return Promise.resolve(); };
              await osRefreshNow(); out.newer = state(); load = realLoad; lastNow = null;
              // failed: triedAt moved with an error
              answers.push({ status: 200, body: view({ triedAt: T2, enabled: true }) }, { status: 202, body: { accepted: true } }, { status: 200, body: view({ triedAt: T3, enabled: true, error: 'network' }) });
              await osRefreshNow(); out.failed = state();
              // refused by the service, then never answered within the bound
              answers.push({ status: 200, body: view({ triedAt: T3, enabled: true }) }, { status: 403 });
              await osRefreshNow(); out.refused = state();
              answers.push({ status: 200, body: view({ triedAt: T3, enabled: true }) }, { status: 202, body: { accepted: true } });
              for (let i = 0; i < 200; i++) answers.push({ status: 200, body: view({ triedAt: T3, enabled: true }) });
              const before = calls.length; await osRefreshNow(); out.noAnswer = state(); out.polls = calls.length - before - 2;
              console.log(JSON.stringify(out));
            })();
            """);
        Assert.False(r.GetProperty("shown").GetProperty("hidden").GetBoolean());   // the service answered the GET: the button shows
        var working = r.GetProperty("working");
        Assert.Equal("outageRefreshing", working.GetProperty("text").GetString());
        Assert.True(working.GetProperty("disabled").GetBoolean());
        Assert.Equal("true", working.GetProperty("busy").GetString());
        var done = r.GetProperty("done");
        Assert.Equal(("outageRefreshed", "rfm ok", false, "false"), (done.GetProperty("text").GetString(), done.GetProperty("kind").GetString(), done.GetProperty("disabled").GetBoolean(), done.GetProperty("busy").GetString()));
        Assert.Equal(("outageRefreshedOld", "rfm"), (r.GetProperty("old").GetProperty("text").GetString(), r.GetProperty("old").GetProperty("kind").GetString()));
        Assert.Equal(("outageRefreshedStale", "rfm"), (r.GetProperty("newer").GetProperty("text").GetString(), r.GetProperty("newer").GetProperty("kind").GetString()));
        var posts = r.GetProperty("posts").EnumerateArray().ToList();
        Assert.Single(posts);   // the click while working sent nothing
        Assert.Equal("/api/settings/outage-schedule/refresh", posts[0][0].GetString());
        Assert.Equal("1", posts[0][1].GetString());
        Assert.Equal(1, r.GetProperty("loads").GetInt32());   // the card is read again once the schedule was read
        Assert.Equal(("outageReadNetwork", "rfm bad"),(r.GetProperty("failed").GetProperty("text").GetString(), r.GetProperty("failed").GetProperty("kind").GetString()));
        Assert.Equal("outageNotChecked", r.GetProperty("refused").GetProperty("text").GetString());
        Assert.Equal("outageRefreshNoAnswer", r.GetProperty("noAnswer").GetProperty("text").GetString());
        Assert.Equal(90, r.GetProperty("polls").GetInt32());
        Assert.False(r.GetProperty("noAnswer").GetProperty("disabled").GetBoolean());
        var (en, uk) = PageI18nTests.Dictionaries(page.Replace("\r\n", "\n", StringComparison.Ordinal));
        foreach (string k in new[] { "outageRefresh", "outageRefreshing", "outageRefreshed", "outageRefreshedOld", "outageRefreshedStale", "outageReadNetwork", "outageReadFormat", "outageReadFailed", "outageReadBlocked", "outageNotChecked", "outageCheckTryAgain", "outageRefreshNoAnswer" })
            Assert.True(en.Contains(k) && uk.Contains(k), k);
    }

    [Fact]
    public void OsSave_AddressThatCannotBeRead_WaitsForTheReadShowsItsFailureAndRedrawsTheCard()
    {
        var r = Run("""
            (async () => {
              await osReady;
              const U = 'https://x.example/404', T1 = '2026-11-27T15:00:00+02:00', T2 = '2026-11-27T15:01:00+02:00';
              // the line next to the field when each poll goes out: "checking" while the forced read runs
              const realFetch = fetch, seen = [];
              fetch = (url, o) => { if (!o || !o.method) seen.push(msg().text); return realFetch(url, o); };
              const save = async (value, ...a) => { $('outageUrl').value = value; answers.push(...a); const l = loads, n = seen.length; await osSave();
                return { ...msg(), loads: loads - l, polls: seen.slice(n), disabled: $('outageSave').disabled }; };
              const out = {};
              // the PUT is taken, the forced read fails on the format two polls later
              out.format = await save(U, { status: 200, body: view({ url: U, effectiveUrl: U, enabled: true }) },
                { status: 200, body: view({ url: U, effectiveUrl: U, enabled: true }) }, { status: 200, body: view({ url: U, effectiveUrl: U, enabled: true, triedAt: T1, error: 'format' }) });
              out.read = await save(U, { status: 200, body: view({ url: U, effectiveUrl: U, enabled: true }) }, { status: 200, body: view({ url: U, effectiveUrl: U, enabled: true, triedAt: T2, error: '' }) });
              // back to the config address with the module on: read again, then the card redrawn
              out.restored = await save('', { status: 200, body: view({ enabled: true }) }, { status: 200, body: view({ enabled: true, triedAt: T2, error: '' }) });
              // back to the config address with the module off: nothing to read, the card redrawn at once
              out.off = await save('', { status: 200, body: view({}) });
              // the read never ends within the bound
              const many = []; for (let i = 0; i < 200; i++) many.push({ status: 200, body: view({ url: U, effectiveUrl: U, enabled: true }) });
              out.never = await save(U, { status: 200, body: view({ url: U, effectiveUrl: U, enabled: true }) }, ...many);
              answers = [];
              console.log(JSON.stringify(out));
            })();
            """);
        var format = r.GetProperty("format");
        Assert.Equal(("outageReadFormat", "msg bad"), (format.GetProperty("text").GetString(), format.GetProperty("kind").GetString()));
        Assert.All(format.GetProperty("polls").EnumerateArray(), p => Assert.Equal("outageRefreshing", p.GetString()));
        Assert.Equal(2, format.GetProperty("polls").GetArrayLength());
        Assert.Equal(1, format.GetProperty("loads").GetInt32());   // the card is read again once the schedule was read
        Assert.False(format.GetProperty("disabled").GetBoolean());
        foreach (var (k, text, polls) in new[] { ("read", "outageSaved", 1), ("restored", "outageCleared", 1), ("off", "outageCleared", 0) })
        {
            var c = r.GetProperty(k);
            Assert.Equal((text, "msg ok", polls, 1), (c.GetProperty("text").GetString(), c.GetProperty("kind").GetString(), c.GetProperty("polls").GetArrayLength(), c.GetProperty("loads").GetInt32()));
        }
        var never = r.GetProperty("never");
        Assert.Equal(("outageRefreshNoAnswer", "msg bad", 90), (never.GetProperty("text").GetString(), never.GetProperty("kind").GetString(), never.GetProperty("polls").GetArrayLength()));
        Assert.False(never.GetProperty("disabled").GetBoolean());
    }

    [Fact]
    public void OsSave_AddressThatCausesNoNewTry_SaysItsResultAtOnce()
    {
        var r = Run("""
            (async () => {
              await osReady;
              const U = 'https://x.example/q', ago = (min) => new Date(Date.now() - min * 60000).toISOString(), young = ago(5), old = ago(40);
              // the page's last view, the address saved, the PUT's answer, then the GETs of a wait
              const save = async (shown, url, answer, ...reads) => {
                osView = shown; $('outageUrl').value = url; answers = [answer, ...reads].map((b) => ({ status: 200, body: b }));
                const n = calls.length; await osSave();
                return [msg().text, msg().kind, calls.length - n - 1, $('outageSave').disabled];
              };
              const conf = view({ enabled: true, triedAt: young, error: '' }), own = view({ url: U, effectiveUrl: U, enabled: true, triedAt: young, error: 'format' });
              const never = view({ enabled: true, error: '' });
              const out = {
                blank: await save(conf, '', conf),
                same: await save(own, U, own),
                // on, but its loop never read and never will (a problem in its settings): nothing to wait for
                stuck: await save(never, '', never),
                // the module back on with the source it read 5 minutes ago: no read is due
                backYoung: await save({ ...own, enabled: false }, U, { ...own, error: '' }),
                // the same, last read 40 minutes ago: a read is due at once, its result is the answer
                backOld: await save({ ...own, enabled: false }, U, { ...own, triedAt: old }, { ...own, triedAt: old }, { ...own, error: '' }),
                // the schedule in use dropped by the save: a read is due
                dropped: await save(own, U, { ...own, triedAt: null, error: '' }, { ...own, error: 'network' }),
              };
              console.log(JSON.stringify(out));
            })();
            """);
        Assert.Equal("""["outageCleared","msg ok",0,false]""", r.GetProperty("blank").GetRawText());
        Assert.Equal("""["outageReadFormat","msg bad",0,false]""", r.GetProperty("same").GetRawText());
        Assert.Equal("""["outageCleared","msg ok",0,false]""", r.GetProperty("stuck").GetRawText());
        Assert.Equal("""["outageSaved","msg ok",0,false]""", r.GetProperty("backYoung").GetRawText());
        Assert.Equal("""["outageSaved","msg ok",2,false]""", r.GetProperty("backOld").GetRawText());
        Assert.Equal("""["outageReadNetwork","msg bad",1,false]""", r.GetProperty("dropped").GetRawText());
        // the page's cadence is the service's
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"const OS_EVERY = {DtekWatcherService.DatasetEvery.TotalMinutes} * 60000;"), PageI18nTests.Page(), StringComparison.Ordinal);
    }

    [Fact]
    public void OsSave_AddressOverTheServicesLimitNotTaken_SaysItIsTooLong()
    {
        // a body far over the HTTP server's own limit gets no answer at all (the connection closes) or a 413
        var r = Run($$"""
            (async () => {
              await osReady;
              const start = 'https://x.example/', of = (n) => start + 'a'.repeat(n - start.length), out = [];
              for (const [n, a] of [[10000, { fail: true }], [10000, { status: 413 }], [{{DtekConfig.MaxUrl + 1}}, { fail: true }], [{{DtekConfig.MaxUrl}}, { fail: true }]]) {
                $('outageUrl').value = of(n); answers = [a];
                await osSave();
                out.push(msg().text + ' ' + msg().kind);
              }
              console.log(JSON.stringify(out));
            })();
            """);
        Assert.Equal(["err_outage_url_long msg bad", "err_outage_url_long msg bad", "err_outage_url_long msg bad", "outageTryAgain msg bad"], r.EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void OutageForm_LeavesTheAddressCheckToThePage()
    {
        // the browser's own check of a url field speaks the browser's language and keeps the submit from the page's words
        Assert.Matches("<form id=\"outageForm\"[^>]* novalidate", PageI18nTests.Page());
    }
}
