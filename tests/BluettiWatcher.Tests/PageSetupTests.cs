using System.Text.Json;

namespace BluettiWatcher.Tests;

/// <summary>
/// The first-run setup card (design.md §4 Reading sources, docs/api.md Setup), run in Jint over the page's own reading-sources
/// block: shown first while /api/health says sources: setup, a scan with every radio state worded, the found stations listed as
/// text, one click saving the picked one, the model picked by hand when the name does not tell it.
/// </summary>
public sealed class PageSetupTests
{
    private const string Start = "// --- reading sources and setup ---";
    private const string End = "// --- end of the reading sources and setup ---";
    private const string CloudStart = "// --- cloud sign-in ---";
    private const string CloudEnd = "// --- end of the cloud sign-in ---";

    /// <summary>
    /// The page's reading-sources block over a recording DOM and fetch, with the page's own osWrite and osRefusal. `routes`
    /// runs before the block (its first read); `answer('METHOD /path', ...answers)` queues answers per route, the last one
    /// staying for every later call, a `held` promise in the answer holding it back. `t` answers the key, so a test sees which text the page chose.
    /// `cloudCard` runs the page's own cloud sign-in block instead of the stand-ins for its state and its load.
    /// </summary>
    internal static JsonElement Run(string routes, string test, bool cloudCard = false)
    {
        string page = PageI18nTests.Page().Replace("\r\n", "\n", StringComparison.Ordinal);
        int a = page.IndexOf(Start, StringComparison.Ordinal), b = page.IndexOf(End, StringComparison.Ordinal);
        Assert.True(a >= 0 && b > a, "the reading sources block is not where the test reads it");
        int ca = page.IndexOf(CloudStart, StringComparison.Ordinal), cb = page.IndexOf(CloudEnd, StringComparison.Ordinal);
        Assert.True(ca >= 0 && cb > ca, "the cloud sign-in block is not where the test reads it");
        string cloud = cloudCard ? page[ca..cb] : """
            var cloudNow = { signIn: { state: 'idle' }, cloud: { state: 'signed-out' } }, cloudBusy = false;
            function loadCloud() { cloudLoads++; }
            """;
        var (en, _) = PageI18nTests.Dictionaries(page);
        string keys = "[" + string.Join(',', en.Order(StringComparer.Ordinal).Select(k => "'" + k + "'")) + "]";
        string script = """
            function mk(id, tag) {
              const e = { id, tag: tag || 'div', hidden: false, disabled: false, checked: false, value: '', type: '', textContent: '', innerHTML: '', className: '', title: '',
                attrs: {}, style: {}, dataset: {}, children: [], focused: 0, scrolled: 0, parentNode: { hidden: false },
                setAttribute(k, v) { this.attrs[k] = String(v); }, getAttribute(k) { return k in this.attrs ? this.attrs[k] : null; }, removeAttribute(k) { delete this.attrs[k]; },
                appendChild(c) { c.parentNode = this; this.children.push(c); return c; },
                replaceChildren(...c) { this.children = []; for (const x of c) this.appendChild(x); },
                click() { return this.onclick ? this.onclick() : undefined; }, focus() { this.focused++; document.activeElement = this; }, scrollIntoView() { this.scrolled++; } };
              Object.defineProperty(e, 'lastChild', { get() { return this.children.length ? this.children[this.children.length - 1] : (this.lc || (this.lc = { textContent: '' })); } });
              return e;
            }
            // hidden in the markup
            const HIDDEN = ['setupCard', 'setupClose', 'srcCard', 'srcOffChip', 'srcOffLine', 'srcMsg', 'ecoChip', 'planChip', 'staleChip', 'maxChip', 'noteChip'];
            const els = {};
            const $ = (id) => els[id] || (els[id] = Object.assign(mk(id), { hidden: HIDDEN.includes(id) }));
            var document = { hidden: false, activeElement: null, createElement: (tag) => mk('', tag), querySelectorAll: () => [], addEventListener() {} };
            const KEYS =
            """ + keys + """
            ;
            const has = (k) => KEYS.includes(k), t = (k, p) => (p ? k + JSON.stringify(p) : k), val = (c) => String(c ?? '');
            var lang = 'en', lastNow = null;
            // the main paint as render leaves it for an old reading: the grid chip named, the stale chip up, a charge and a load in the tiles
            let shows = 0, loads = 0, cloudLoads = 0;
            function show() { shows++; $('gridChip').lastChild.textContent = 'gridOn'; $('staleChip').hidden = false; $('maxChip').hidden = false; $('pct').textContent = '87%'; $('load').innerHTML = '300<small>W</small>'; srcPaintOff(); }
            function load() { loads++; return Promise.resolve(); }
            const timers = []; function setTimeout(f) { timers.push(f); return timers.length; } function clearTimeout() {}
            const calls = [], routes = {};
            function fetch(url, o) {
              o = o || {}; const method = o.method || 'GET';
              calls.push({ url, method, station: (o.headers || {})['X-Station'] || null, body: o.body === undefined ? null : o.body });
              const q = routes[method + ' ' + url];
              if (!q || !q.length) return Promise.reject(new Error('no answer for ' + method + ' ' + url));
              const a = q.length > 1 ? q.shift() : q[0];
              if (a.fail) return Promise.reject(new TypeError('Failed to fetch'));
              const r = { ok: a.status < 300, status: a.status, json: () => (a.body === undefined ? Promise.reject(new SyntaxError('no body')) : Promise.resolve(JSON.parse(JSON.stringify(a.body)))) };
              return a.held ? a.held.then(() => r) : Promise.resolve(r);   // held: the answer comes when the test lets it
            }
            const answer = (key, ...a) => { routes[key] = a; };
            const health = (sources) => ({ status: 200, body: { ok: true, problem: null, sources, readingSource: sources === 'off' ? 'off' : 'auto' } });
            const sources = (...list) => ({ status: 200, body: list });
            """ + "\n" + PageI18nTests.FunctionText(page, "osWrite") + "\n" + PageI18nTests.FunctionText(page, "osRefusal") + "\n" + routes + "\n" + cloud + "\n" + page[a..b] + "\n" + test;
        return JsonElement.Parse(PageI18nTests.RunScript(script));
    }

    [Fact]
    public void SetupFind_WhileTheScanRuns_ShowsABusyButtonAndABarFillingOverTheScanAndEveryEndClearsBoth()
    {
        string page = PageI18nTests.Page().Replace("\r\n", "\n", StringComparison.Ordinal);
        // the spinner is the busy button's own CSS (no native one); the bar is the status line's, over its text, under the buttons
        Assert.Contains("#setupFind[aria-busy=true]::before{", page, StringComparison.Ordinal);
        Assert.Contains("#setupMsg.scan::before{", page, StringComparison.Ordinal);
        Assert.Contains("@media(prefers-reduced-motion:reduce){#setupMsg.scan::before{", page, StringComparison.Ordinal);   // still shown, static
        // the page's scan length is the service's
        int at = page.IndexOf("const SETUP_SCAN_MS = ", StringComparison.Ordinal);
        Assert.True(at >= 0, "SETUP_SCAN_MS is missing");
        string ms = page[(at + "const SETUP_SCAN_MS = ".Length)..page.IndexOf(';', at, StringComparison.Ordinal)];
        Assert.Equal(Io.Ble.StationScan.Duration.TotalMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture), ms);

        var r = Run("""
            answer('GET /api/health', health('setup'));
            answer('GET /api/reading-sources', sources({ id: 'bluetooth', enabled: true, available: false, problem: { code: 'no-station', text: 'no mac' } },
              { id: 'cloud', enabled: false, available: false, problem: { code: 'signed-out', text: 'no token' } }));
            answer('GET /api/setup/models', { status: 200, body: ['AC200M'] });
            """, """
            (async () => {
              await srcReady;
              const look = () => [$('setupFind').disabled, $('setupFind').getAttribute('aria-busy'), $('setupMsg').className.split(' ').includes('scan'), $('setupMsg').style.animationDuration || ''];
              const out = { idle: look() };
              for (const [k, a] of [['found', { status: 200, body: { radio: 'on', stations: [{ address: 'AA:BB:CC:DD:EE:01', name: 'AC200PL1', model: 'AC200PL', rssi: -58 }] } }],
                ['none', { status: 200, body: { stations: [], radio: 'on' } }], ['busy', { status: 200, body: { stations: [], radio: 'busy' } }],
                ['off', { status: 200, body: { stations: [], radio: 'off' } }], ['failed', { status: 500 }], ['down', { fail: true }]]) {
                answer('POST /api/setup/scan', a);
                const p = setupFind();
                out[k] = { during: look() };
                await p;
                out[k].after = look();
              }
              console.log(JSON.stringify(out));
            })();
            """);
        Assert.Equal("""[false,"false",false,"10000ms"]""", r.GetProperty("idle").GetRawText());
        foreach (string k in new[] { "found", "none", "busy", "off", "failed", "down" })
        {
            Assert.Equal("""[true,"true",true,"10000ms"]""", r.GetProperty(k).GetProperty("during").GetRawText());
            Assert.Equal("""[false,"false",false,"10000ms"]""", r.GetProperty(k).GetProperty("after").GetRawText());
        }
    }

    [Fact]
    public void Setup_card_finds_lists_and_saves_a_station_with_every_state_shown()
    {
        // markup: the setup card is the first card after the header, with its two ways in, a status line and the list
        string page = PageI18nTests.Page();
        int head = page.IndexOf("<div class=\"card head\">", StringComparison.Ordinal), card = page.IndexOf("id=\"setupCard\"", StringComparison.Ordinal);
        int top = page.IndexOf("<div class=\"top\">", StringComparison.Ordinal);
        Assert.True(head >= 0 && card > head && card < top, "the setup card is not the first card after the header");
        string setup = page[card..top];
        Assert.Contains("<button id=\"setupFind\" data-i18n=\"setupFind\"></button>", setup, StringComparison.Ordinal);
        Assert.Contains("<button id=\"setupCloud\" data-i18n=\"setupCloud\"></button>", setup, StringComparison.Ordinal);
        Assert.Contains("id=\"setupMsg\" role=\"status\" aria-live=\"polite\"", setup, StringComparison.Ordinal);
        Assert.Contains("<ul id=\"setupList\"", setup, StringComparison.Ordinal);

        var r = Run("""
            answer('GET /api/health', health('setup'));
            answer('GET /api/reading-sources', sources({ id: 'bluetooth', enabled: true, available: false, problem: { code: 'no-station', text: 'no mac' } },
              { id: 'cloud', enabled: false, available: false, problem: { code: 'signed-out', text: 'no token' } }));
            """, """
            (async () => {
              await srcReady;
              const msg = () => ({ text: $('setupMsg').textContent, kind: $('setupMsg').className });
              const out = { first: { card: !$('setupCard').hidden, close: !$('setupClose').hidden, cloud: !$('setupCloud').parentNode.hidden } };
              const scan = async (a) => {
                answer('POST /api/setup/scan', a);
                const p = setupFind();
                const during = { ...msg(), disabled: $('setupFind').disabled, busy: $('setupFind').getAttribute('aria-busy') };
                const again = setupFind();   // a second press while one runs sends nothing
                await p; await again;
                return { during, after: msg(), disabled: $('setupFind').disabled, rows: $('setupList').children.length };
              };
              out.radioOff = await scan({ status: 200, body: { stations: [], radio: 'off' } });
              out.noAdapter = await scan({ status: 200, body: { stations: [], radio: 'none' } });
              out.busy = await scan({ status: 200, body: { stations: [], radio: 'busy' } });
              out.failed = await scan({ status: 200, body: { stations: [], radio: 'failed' } });
              out.nothing = await scan({ status: 200, body: { stations: [], radio: 'on' } });
              out.down = await scan({ fail: true });
              answer('GET /api/setup/models', { status: 200, body: ['AC200M', 'AC200PL', 'AC60'] });
              out.found = await scan({ status: 200, body: { radio: 'on', stations: [
                { address: 'AA:BB:CC:DD:EE:01', name: 'AC200PL2427000000', model: 'AC200PL', rssi: -58 },
                { address: 'AA:BB:CC:DD:EE:02', name: '<img src=x onerror=alert(1)>', model: '', rssi: -82 }] } });
              const row = (li) => ({ title: li.title, html: li.innerHTML, parts: li.children.map((c) => c.tag === 'select' ? 'select:' + c.children.map((o) => o.value).join('|') + ':' + c.getAttribute('aria-label')
                : c.tag === 'button' ? 'button:' + c.textContent + ':' + c.disabled : c.textContent) });
              out.rows = $('setupList').children.map(row);
              out.scans = calls.filter((c) => c.url === '/api/setup/scan').map((c) => c.method + ' ' + c.station);
              // one click on a station whose model is known: refused by the service in its own words
              answer('PUT /api/setup/station', { status: 400, body: { code: 'station-not-scanned', text: 'not in the last scan' } });
              let first = $('setupList').children[0], use = first.children[first.children.length - 1];
              let p = use.click(); out.saving = { ...msg(), findDisabled: $('setupFind').disabled }; await p;
              out.refused = { ...msg(), rows: $('setupList').children.length };
              // the model picked by hand, then one click saves it
              let li = $('setupList').children[1], sel = li.children.find((c) => c.tag === 'select');
              sel.value = 'AC200M'; sel.onchange();
              li = $('setupList').children[1];
              const btn = li.children[li.children.length - 1];
              out.pickEnabled = !btn.disabled;
              answer('PUT /api/setup/station', { status: 200, body: { address: 'AA:BB:CC:DD:EE:02', model: 'AC200M' } });
              answer('GET /api/health', health('on'));
              await btn.click();
              out.saved = { ...msg(), card: !$('setupCard').hidden, close: !$('setupClose').hidden, loads, cloudLoads, rows: $('setupList').children.length };
              out.puts = calls.filter((c) => c.method === 'PUT').map((c) => [c.url, c.station, c.body]);
              $('setupClose').click(); out.closed = !$('setupCard').hidden;
              console.log(JSON.stringify(out));
            })();
            """);

        var first = r.GetProperty("first");
        Assert.True(first.GetProperty("card").GetBoolean());
        Assert.False(first.GetProperty("close").GetBoolean());   // nothing reads yet: the card cannot be closed
        Assert.True(first.GetProperty("cloud").GetBoolean());
        // working within the press, then each state in its own words
        foreach (var (k, text, kind) in new[]
        {
            ("radioOff", "setupRadioOff", "note bad"), ("noAdapter", "setupNoAdapter", "note bad"), ("busy", "setupBusy", "note"),
            ("failed", "setupFailed", "note bad"), ("nothing", "setupNone", "note"), ("down", "cloudNoService", "note bad"), ("found", "setupFound", "note"),
        })
        {
            var c = r.GetProperty(k);
            Assert.Equal("setupScanning", c.GetProperty("during").GetProperty("text").GetString());
            Assert.True(c.GetProperty("during").GetProperty("disabled").GetBoolean(), k);
            Assert.Equal("true", c.GetProperty("during").GetProperty("busy").GetString());
            Assert.Equal((text, kind), (c.GetProperty("after").GetProperty("text").GetString(), c.GetProperty("after").GetProperty("kind").GetString()));
            Assert.False(c.GetProperty("disabled").GetBoolean(), k);
            Assert.Equal(k == "found" ? 2 : 0, c.GetProperty("rows").GetInt32());
        }
        Assert.Equal(Enumerable.Repeat("POST 1", 7), r.GetProperty("scans").EnumerateArray().Select(e => e.GetString()));
        // a row per station: its name as text (never markup), model or the model pick, signal in words, one button
        var rows = r.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal("AA:BB:CC:DD:EE:01", rows[0].GetProperty("title").GetString());
        Assert.Equal(["AC200PL2427000000", "AC200PL", "setupSignalStrong", "button:setupUse:false"], rows[0].GetProperty("parts").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(["<img src=x onerror=alert(1)>", "select:|AC200M|AC200PL|AC60:setupModel", "setupSignalWeak", "button:setupUse:true"], rows[1].GetProperty("parts").EnumerateArray().Select(e => e.GetString()));
        Assert.All(rows, row => Assert.Equal("", row.GetProperty("html").GetString()));
        // saving shows at once; a refusal keeps the list to pick again
        Assert.Equal(("setupSaving", true), (r.GetProperty("saving").GetProperty("text").GetString(), r.GetProperty("saving").GetProperty("findDisabled").GetBoolean()));
        Assert.Equal(("err_station_not_scanned", "note bad", 2), (r.GetProperty("refused").GetProperty("text").GetString(), r.GetProperty("refused").GetProperty("kind").GetString(), r.GetProperty("refused").GetProperty("rows").GetInt32()));
        Assert.True(r.GetProperty("pickEnabled").GetBoolean());
        var saved = r.GetProperty("saved");
        Assert.Equal(("setupSaved", "note ok"), (saved.GetProperty("text").GetString(), saved.GetProperty("kind").GetString()));
        Assert.True(saved.GetProperty("card").GetBoolean());    // the done state stays where the user looked
        Assert.True(saved.GetProperty("close").GetBoolean());   // a station reads now: the card can be closed
        Assert.Equal(0, saved.GetProperty("rows").GetInt32());
        Assert.Equal(1, saved.GetProperty("loads").GetInt32());
        Assert.True(saved.GetProperty("cloudLoads").GetInt32() >= 1);
        Assert.False(r.GetProperty("closed").GetBoolean());
        var puts = r.GetProperty("puts").EnumerateArray().ToList();
        Assert.Equal(2, puts.Count);
        Assert.All(puts, p => Assert.Equal(("/api/setup/station", "1"), (p[0].GetString(), p[1].GetString())));
        Assert.Equal("{\"address\":\"AA:BB:CC:DD:EE:01\",\"model\":\"AC200PL\"}", puts[0][2].GetString());
        Assert.Equal("{\"address\":\"AA:BB:CC:DD:EE:02\",\"model\":\"AC200M\"}", puts[1][2].GetString());

        // every text of the card and every refusal code of the setup routes in both languages
        var (en, uk) = PageI18nTests.Dictionaries(page.Replace("\r\n", "\n", StringComparison.Ordinal));
        string[] texts = ["setupTitle", "setupFind", "setupCloud", "setupScanning", "setupFound", "setupNone", "setupRadioOff", "setupNoAdapter", "setupBusy", "setupFailed",
            "setupChange", "setupClose", "setupUse", "setupModel", "setupPickModel", "setupSaving", "setupSaved", "setupSignalStrong", "setupSignalMedium", "setupSignalWeak"];
        foreach (string k in texts.Concat(PageCodes.SetupRefusals.Select(c => "err_" + c.Replace('-', '_'))))
            Assert.True(en.Contains(k) && uk.Contains(k), k);
    }

    [Fact]
    public void LoadCloud_SignInEnds_ReadsTheSourcesAtOnce()
    {
        // the page's own loadCloud over a fake /api/cloud: waiting, still waiting, then signed in
        string page = PageI18nTests.Page().Replace("\r\n", "\n", StringComparison.Ordinal);
        string script = """
            var cloudNow = null, cloudUrl = 'https://sso.example/', srcLoads = 0;
            function paintCloud() {} function scheduleCloud() {} function srcLoad() { srcLoads++; return Promise.resolve(); }
            const states = ['idle', 'waiting', 'waiting', 'ok'];
            function fetch() { const s = states.shift(); return Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve({ signIn: { state: s === 'ok' ? 'idle' : s }, cloud: { state: s === 'ok' ? 'ok' : 'signed-out' } }) }); }
            """ + "\n" + PageI18nTests.FunctionText(page, "loadCloud") + "\n" + """
            (async () => {
              const seen = [];
              for (let i = 0; i < 4; i++) { await loadCloud(); seen.push(srcLoads); }
              console.log(JSON.stringify({ seen }));
            })();
            """;
        var r = JsonElement.Parse(PageI18nTests.RunScript(script));
        // nothing on the first read or while waiting; one read of the sources when the waiting ends
        Assert.Equal([0, 0, 0, 1], r.GetProperty("seen").EnumerateArray().Select(e => e.GetInt32()));
    }
}
