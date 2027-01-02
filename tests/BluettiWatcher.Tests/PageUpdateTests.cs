using System.Text.Json;
using System.Text.RegularExpressions;

namespace BluettiWatcher.Tests;

/// <summary>
/// The updates block of the Settings card and the header's link to it, run in Jint over the page's own block with its English
/// words, its main read (fetchAndShow) and its modes read (mpRefresh), on a clock the test moves.
/// </summary>
public sealed class PageUpdateTests
{
    private const string Start = "// --- updates ---";
    private const string End = "// --- end of updates ---";
    private static readonly string[] PageFunctions = ["load", "takeAnswer", "mergeRows", "fetchAndShow", "mpRefresh", "osWrite"];
    private static readonly string[] OfferParts = ["updBox", "updNew", "updGo", "updChip", "updNotes", "updAutoRow"];

    private static string Between(string page, string start, string end)
    {
        int a = page.IndexOf(start, StringComparison.Ordinal), b = page.IndexOf(end, Math.Max(0, a), StringComparison.Ordinal);
        Assert.True(a >= 0 && b > a, $"{start} is not where the test reads it");
        return page[a..b];
    }

    private static string Line(string page, string pattern)
    {
        var m = Regex.Match(page, pattern, RegexOptions.Multiline);
        Assert.True(m.Success, $"{pattern} is not where the test reads it");
        return m.Value;
    }

    /// <summary>
    /// `first` is the answer the page opens with. `answer` is what the service says from then on ({ status, body }, null = it does
    /// not answer), `press` what it says to the next write; `after(ms)` moves the clock and runs what falls due.
    /// </summary>
    private static JsonElement Run(string first, string test)
    {
        string page = PageI18nTests.Page().Replace("\r\n", "\n", StringComparison.Ordinal);
        string own = string.Join('\n', PageFunctions.Select(f => PageI18nTests.FunctionText(page, f)));
        string script = $$"""
            const els = {};
            const $ = (id) => els[id] || (els[id] = { id, hidden: false, textContent: '', className: '', disabled: false, attrs: {}, copy: null, focused: 0, scrolled: 0,
              setAttribute(k, v) { this.attrs[k] = String(v); }, removeAttribute(k) { delete this.attrs[k]; delete this[k]; }, getAttribute(k) { return this.attrs[k] ?? null; },
              append(x) { this.copy = x; }, focus() { this.focused++; }, scrollIntoView() { this.scrolled++; } });
            const seen = [], langs = [];
            var document = { hidden: false, activeElement: null, body: { classList: { toggle() {} } }, querySelectorAll: () => [{ addEventListener: (e, f) => langs.push(f) }], addEventListener: (e, f) => seen.push(f) };
            let reloads = 0; const location = { reload() { reloads++; } };
            const copied = [], navigator = { clipboard: { writeText: (x) => { copied.push(x); return Promise.resolve(); } } };
            {{Between(page, "const I18N = {", "// The page's language:")}}
            let lang = 'en';
            {{Line(page, @"^function t\(.*$")}}
            {{Line(page, "^const has = .*;$")}}
            let clock = 1800000000000; Date.now = () => clock;
            let timers = [], ids = 0;
            function setTimeout(f, ms) { timers.push({ id: ++ids, at: clock + ms, f }); return ids; }
            function clearTimeout(id) { timers = timers.filter((x) => x.id !== id); }
            const settle = async () => { for (let i = 0; i < 40; i++) await null; };
            const after = async (ms) => {
              const end = clock + ms;
              for (;;) {
                const due = timers.filter((x) => x.at <= end).sort((a, b) => a.at - b.at)[0];
                if (!due) break;
                clearTimeout(due.id); clock = Math.max(clock, due.at); due.f(); await settle();
              }
              clock = end; await settle();
            };
            var mpDraft = null, mpRulesDirty = false, mpMsg = null, mpView = { activeModeId: 'eco' }, mpGen = 0, mpBusy = false, mpChase = 0, mpEngine = 'v2';
            function mpPaintTop() {} function mpCopyDetails(raw) { return raw; }
            let lastRows = null, lastNow = null, shown = 0, downs = 0; function show() { shown++; } function paintDown() { downs++; }
            {{Line(page, "^const SPAN = .*;$")}}
            {{Line(page, "^let nowText = .*;$")}}
            {{Line(page, "^var reqSeq = .*;$")}}
            {{own}}
            const calls = [], asks = () => calls.filter((c) => c.url === '/api/update' && c.method === 'GET').length;
            const say = (a) => (a ? Promise.resolve({ ok: a.status < 300, status: a.status, text: () => Promise.resolve('{}'),
              json: () => (a.body === undefined ? Promise.reject(new SyntaxError('no body')) : Promise.resolve(JSON.parse(JSON.stringify(a.body)))) }) : Promise.reject(new TypeError('Failed to fetch')));
            const view = (o) => ({ status: 200, body: { current: '2.2.0', latest: null, state: 'current', auto: false, checkedAt: '2026-12-30T10:00:00+02:00', notesUrl: null, canInstall: false, problem: null, broker: { state: 'none', version: null, problem: null }, ...o } });
            const NEW = { latest: '2.2.1', state: 'available', canInstall: true, notesUrl: 'https://github.com/vitaliy-shatskiy/bluetti-watcher/releases/tag/v2.2.1' };
            const refused = (code) => ({ status: 409, body: { code, message: 'the service says ' + code } });
            const problem = (code, ...args) => ({ code, text: 'the service says ' + code, args });
            let answer, press = null;
            function fetch(url, o) {
              const method = (o && o.method) || 'GET';
              calls.push({ url, method, guard: ((o && o.headers) || {})['X-Station'] || null, body: (o && o.body) || null });
              if (method !== 'GET') return say(press);
              if (url.startsWith('/api/update')) return say(answer);
              return say(answer && { status: 200, body: { rows: [] } });
            }
            const state = (id) => ({ shown: !$(id).hidden, text: $(id).textContent, enabled: !$(id).disabled });
            const line = (id) => [$(id).textContent, $(id).className];
            answer = {{first}};
            """ + "\n" + Between(page, Start, End) + "\n(async () => {\nawait updReady; const out = {};\n" + test + "\nconsole.log(JSON.stringify(out));\n})();";
        return JsonElement.Parse(PageI18nTests.RunScript(script));
    }

    private static string? Text(JsonElement r, string name) => r.GetProperty(name).GetProperty("text").GetString();

    private static bool Shown(JsonElement r, string name) => r.GetProperty(name).GetProperty("shown").GetBoolean();

    [Fact]
    public void Available_ShowsTheVersionAndTheButton()
    {
        var r = Run("view(NEW)", """
            for (const id of ['updBox', 'updCur', 'updOut', 'updNew', 'updGo', 'updChip', 'updNotes', 'updAutoRow', 'updBroker']) out[id] = state(id);
            out.href = $('updNotes').href; out.auto = $('updAuto').attrs['aria-checked']; out.msg = line('updMsg');
            $('updChip').onclick(); out.led = [$('updBox').scrolled, $('updGo').focused];
            press = { ...view({ ...NEW, state: 'downloading', canInstall: false }), status: 202 }; answer = press;
            const p = $('updGo').onclick(); out.pressed = state('updGo'); out.held = updHolds(); $('updGo').onclick(); await p;
            out.downloading = state('updGo'); out.header = $('updChip').textContent;
            out.writes = calls.filter((c) => c.method !== 'GET').map((c) => [c.method, c.url, c.guard]);
            const n = asks(); await after(10000); out.followed = asks() - n;
            """);
        Assert.Equal("Version 2.2.0", Text(r, "updCur"));
        Assert.Equal("Version 2.2.1 is out", Text(r, "updOut"));
        Assert.Equal("Version 2.2.1 is out", Text(r, "updChip"));
        Assert.Equal("Update", Text(r, "updGo"));
        Assert.All(OfferParts, id => Assert.True(Shown(r, id), id));
        Assert.False(Shown(r, "updBroker"));
        Assert.Equal("https://github.com/vitaliy-shatskiy/bluetti-watcher/releases/tag/v2.2.1", r.GetProperty("href").GetString());
        Assert.Equal("false", r.GetProperty("auto").GetString());
        Assert.Equal("""["","msg"]""", r.GetProperty("msg").GetRawText());
        Assert.Equal("[1,1]", r.GetProperty("led").GetRawText());
        // the press shows at once, a second one sends nothing, then the download is followed every 2 seconds
        Assert.Equal("""{"shown":true,"text":"Downloading…","enabled":false}""", r.GetProperty("pressed").GetRawText());
        Assert.Equal("""{"shown":true,"text":"Downloading…","enabled":false}""", r.GetProperty("downloading").GetRawText());
        Assert.True(r.GetProperty("held").GetBoolean());   // the service may stop before the press's answer is read
        Assert.Equal("Updating to version 2.2.1", r.GetProperty("header").GetString());
        Assert.Equal("""[["POST","/api/update/install","1"]]""", r.GetProperty("writes").GetRawText());
        Assert.Equal(5, r.GetProperty("followed").GetInt32());
    }

    [Fact]
    public void MainsOff_SaysTheUpdateNeedsTheMains()
    {
        var r = Run("view({ ...NEW, canInstall: false, problem: problem('needs-mains') })", """
            out.msg = line('updMsg'); out.go = state('updGo'); out.link = state('updChip');
            // pressed on a view from before the cut: refused, the same words, gone once the service offers the button again
            answer = view(NEW); await after(60000); out.back = [line('updMsg'), $('updGo').hidden];
            press = refused('needs-mains'); answer = view({ ...NEW, canInstall: false, problem: problem('needs-mains') });
            await $('updGo').onclick(); out.refused = [$('updMsg').textContent, $('updGo').hidden];
            answer = view(NEW); await after(60000); out.again = [line('updMsg'), $('updGo').hidden];
            """);
        const string words = "The update needs the mains. Install it once the power is back";
        Assert.Equal($"""["{words}","msg"]""", r.GetProperty("msg").GetRawText());
        Assert.False(Shown(r, "go"));
        Assert.True(Shown(r, "link"));
        Assert.Equal("""[["","msg"],false]""", r.GetProperty("back").GetRawText());
        Assert.Equal($"""["{words}",true]""", r.GetProperty("refused").GetRawText());
        Assert.Equal("""[["","msg"],false]""", r.GetProperty("again").GetRawText());
    }

    [Fact]
    public void Failed_NamesTheVersionAndTheReason()
    {
        var r = Run("view({ ...NEW, state: 'failed', problem: problem('health', '2.2.1') })", """
            out.msg = line('updMsg'); out.go = state('updGo');
            out.named = {};
            for (const code of ['installer-failed', 'interrupted', 'hung', 'step-failed']) { answer = view({ ...NEW, state: 'failed', problem: problem(code, '2.2.1') }); await after(60000); out.named[code] = $('updMsg').textContent; }
            """);
        Assert.Equal("""["Version 2.2.1 did not start, so the previous one was put back. Try again or wait for the next version","msg bad"]""", r.GetProperty("msg").GetRawText());
        Assert.Equal("""{"shown":true,"text":"Try again","enabled":true}""", r.GetProperty("go").GetRawText());
        var named = r.GetProperty("named").EnumerateObject().Select(p => p.Value.GetString()!).ToList();
        Assert.Equal(4, named.Distinct(StringComparer.Ordinal).Count());
        Assert.All(named, s => Assert.Contains("ersion 2.2.1 ", s, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("problem('brand-new')", "the service says brand-new")]
    [InlineData("problem('health')", "the service says health")]   // a code whose version did not come: never a bare {0}
    public void Problem_ThePageCannotWord_IsSaidWithItsTextBehindTheIcon(string problem, string copy)
    {
        var r = Run($"view({{ ...NEW, state: 'failed', problem: {problem} }})", "out.msg = $('updMsg').textContent; out.copy = $('updMsg').copy;");
        Assert.Equal("The service sent a notice this page does not know yet", r.GetProperty("msg").GetString());
        Assert.Equal(copy, r.GetProperty("copy").GetString());
    }

    [Fact]
    public void Blocked_ShowsTheReasonAndTheLink()
    {
        var r = Run("view({ ...NEW, state: 'blocked', canInstall: false, problem: problem('task-rights') })", """
            out.msg = line('updMsg'); out.go = state('updGo'); out.notes = state('updNotes');
            answer = view({ ...NEW, state: 'blocked', canInstall: false, problem: problem('task-rights'), notesUrl: 'javascript:alert(1)' }); await after(60000);
            out.foreign = [$('updNotes').hidden, $('updNotes').href ?? null];
            """);
        Assert.Equal("""["The program may not change its own scheduled task. Install the release by hand once, later updates will work from here","msg warn"]""", r.GetProperty("msg").GetRawText());
        Assert.False(Shown(r, "go"));
        Assert.Equal("""{"shown":true,"text":"Open the release page","enabled":true}""", r.GetProperty("notes").GetRawText());
        Assert.Equal("[true,null]", r.GetProperty("foreign").GetRawText());
    }

    [Fact]
    public void StepFailed_ShowsTheLinkToTheInstallerItNames()
    {
        var r = Run("view({ current: '2.2.1', problem: problem('step-failed', '2.2.1'), notesUrl: NEW.notesUrl })", """
            out.msg = line('updMsg'); out.offer = state('updNew'); out.link = state('updFix'); out.href = $('updFix').href;
            answer = view({ ...NEW, current: '2.2.1', latest: '2.2.2' }); await after(60000); out.offered = $('updFix').hidden;
            """);
        Assert.Equal("""["Version 2.2.1 is installed, but one of the last steps failed. Run the installer of this release by hand once","msg warn"]""", r.GetProperty("msg").GetRawText());
        Assert.False(Shown(r, "offer"));
        Assert.Equal("""{"shown":true,"text":"Open the release page","enabled":true}""", r.GetProperty("link").GetRawText());
        Assert.Equal("https://github.com/vitaliy-shatskiy/bluetti-watcher/releases/tag/v2.2.1", r.GetProperty("href").GetString());
        Assert.True(r.GetProperty("offered").GetBoolean());   // an offer has its own link
    }

    [Fact]
    public void CheckTurnedOff_IsOneLine()
    {
        var r = Run("view({ latest: '2.2.1', state: 'off', checkedAt: null, broker: { state: 'offered', version: '2.1.0', problem: null } })",
            "out.off = ['updBox', 'updNew', 'updAutoRow', 'updBroker', 'updChip'].map((id) => !$(id).hidden); out.text = [$('updCur').textContent, $('updState').textContent, $('updMsg').textContent];");
        Assert.Equal("[true,false,false,false,false]", r.GetProperty("off").GetRawText());
        Assert.Equal("""["Version 2.2.0","Update checks are turned off",""]""", r.GetProperty("text").GetRawText());
    }

    [Fact]
    public void Installing_ServiceAway_SaysSoAndReloadsForTheNewVersion()
    {
        var r = Run("view({ ...NEW, state: 'installing', canInstall: false })", """
            out.msg = line('updMsg'); out.go = $('updGo').textContent;
            answer = null; await after(4000); load(); mpRefresh(); await settle();
            out.away = { msg: $('updMsg').textContent, header: $('updChip').textContent, downs, modes: mpMsg };
            // the new version answers while a mode is being edited: the reload waits for the editor
            mpDraft = {}; answer = view({ current: '2.2.1' }); await after(2000); out.editing = reloads;
            mpDraft = null; await after(60000); out.reloads = reloads; await after(60000); out.once = reloads;
            """);
        Assert.Equal("""["The service stops for some seconds. This page shows the new version by itself","msg"]""", r.GetProperty("msg").GetRawText());
        Assert.Equal("Installing…", r.GetProperty("go").GetString());
        Assert.Equal("""{"msg":"The service stops for some seconds. This page shows the new version by itself","header":"Updating to version 2.2.1","downs":0,"modes":null}""", r.GetProperty("away").GetRawText());
        Assert.Equal(0, r.GetProperty("editing").GetInt32());
        Assert.Equal(1, r.GetProperty("reloads").GetInt32());
        Assert.Equal(1, r.GetProperty("once").GetInt32());
    }

    [Fact]
    public void Installing_NotBackWithinFiveMinutes_IsTheUsualDownView()
    {
        var r = Run("view({ ...NEW, state: 'installing', canInstall: false })", """
            answer = null; await after(2000); const lost = clock;
            await after(298000); out.before = downs;
            await after(4000); out.after = downs; out.since = downSince - lost; out.msg = line('updMsg'); out.link = $('updChip').hidden;
            const n = asks(); await after(300000); out.asks = asks() - n;
            // back with the old version: no reload, fresh readings at once, the reason said
            answer = view({ ...NEW, state: 'failed', problem: problem('health', '2.2.1') }); await after(60000); out.back = [downSince, reloads, $('updMsg').className];
            """);
        Assert.Equal(0, r.GetProperty("before").GetInt32());
        Assert.Equal(1, r.GetProperty("after").GetInt32());
        Assert.Equal(0, r.GetProperty("since").GetInt64());
        Assert.Equal("""["The service has not come back after the update. It repairs itself within 10 minutes while you are signed in to Windows","msg bad"]""", r.GetProperty("msg").GetRawText());
        Assert.True(r.GetProperty("link").GetBoolean());
        Assert.Equal(5, r.GetProperty("asks").GetInt32());
        Assert.Equal("""[0,0,"msg bad"]""", r.GetProperty("back").GetRawText());
    }

    [Fact]
    public void ServiceDown_WithNoUpdateUnderWay_IsTheUsualDownViewAtOnce()
    {
        var r = Run("view(NEW)", "answer = null; load(); mpRefresh(); await settle(); out.downs = downs; out.modes = mpMsg.down;");
        Assert.Equal(1, r.GetProperty("downs").GetInt32());
        Assert.True(r.GetProperty("modes").GetBoolean());
    }

    [Fact]
    public void Polling_IsOnceAMinuteAndStopsWhileHidden()
    {
        var r = Run("view({})", """
            out.first = asks(); await after(59000); out.minute = asks(); await after(1000); out.then = asks();
            document.hidden = true; seen.forEach((f) => f()); await after(600000); out.hidden = asks();
            document.hidden = false; seen.forEach((f) => f()); await after(0); out.back = asks();
            for (let i = 0; i < 5; i++) { document.hidden = !document.hidden; seen.forEach((f) => f()); await after(1000); }
            document.hidden = false; seen.forEach((f) => f()); await after(0); out.flips = asks();
            """);
        Assert.Equal("""{"first":1,"minute":1,"then":2,"hidden":2,"back":3,"flips":3}""", r.GetRawText());
    }

    [Fact]
    public void OlderService_HidesTheBlockAndIsNotAskedAgain()
    {
        var r = Run("{ status: 404 }", "out.box = $('updBox').hidden; out.link = $('updChip').hidden; await after(600000); out.asks = asks();");
        Assert.Equal("""{"box":true,"link":true,"asks":1}""", r.GetRawText());
    }

    [Fact]
    public void AutomaticSwitch_IsWrittenAndARefusedChangeSpringsBack()
    {
        var r = Run("view({})", """
            const on = () => $('updAuto').attrs['aria-checked'];
            press = view({ auto: true }); let p = $('updAuto').onclick(); out.atOnce = on(); await p; out.saved = on();
            press = null; await $('updAuto').onclick(); out.failed = [on(), ...line('updMsg')];
            press = { status: 403 }; await $('updAuto').onclick(); out.refused = [on(), ...line('updMsg')];
            out.writes = calls.filter((c) => c.method === 'PUT').map((c) => [c.url, c.guard, c.body]);
            """);
        Assert.Equal("true", r.GetProperty("atOnce").GetString());
        Assert.Equal("true", r.GetProperty("saved").GetString());
        Assert.Equal("""["true","The service did not answer. Try again","msg bad"]""", r.GetProperty("failed").GetRawText());
        Assert.Equal("""["true","The service did not take the request. Reload the page","msg bad"]""", r.GetProperty("refused").GetRawText());
        var writes = r.GetProperty("writes").EnumerateArray().Select(w => string.Join(' ', w.EnumerateArray().Select(x => x.GetString()))).ToList();
        Assert.Equal(["/api/update 1 {\"auto\":true}", "/api/update 1 {\"auto\":false}", "/api/update 1 {\"auto\":false}"], writes);
    }

    [Fact]
    public void BrokerWaiting_PointsAtTheTaskbar()
    {
        var r = Run("view({ broker: { state: 'offered', version: '2.2.0', problem: null } })", """
            out.name = $('updBrokerName').textContent; out.offered = state('updBrokerGo');
            press = { ...view({ broker: { state: 'waiting', version: '2.2.0', problem: null } }), status: 202 }; answer = press;
            await $('updBrokerGo').onclick(); out.waiting = state('updBrokerGo'); out.msg = line('updBrokerMsg'); out.cmd = $('updCmd').hidden;
            out.write = calls.filter((c) => c.method !== 'GET').map((c) => [c.method, c.url, c.guard]);
            """);
        Assert.Equal("Administrator helper 2.2.0 is out of date", r.GetProperty("name").GetString());
        Assert.True(Shown(r, "offered"));
        Assert.False(Shown(r, "waiting"));
        Assert.Equal("""["Windows asks for your permission. The request may be blinking in the taskbar","msg"]""", r.GetProperty("msg").GetRawText());
        Assert.True(r.GetProperty("cmd").GetBoolean());
        Assert.Equal("""[["POST","/api/update/broker","1"]]""", r.GetProperty("write").GetRawText());
    }

    [Fact]
    public void BrokerDeclined_IsSaid()
    {
        var r = Run("view({ broker: { state: 'waiting', version: '2.2.0', problem: null } })", """
            answer = view({ broker: { state: 'offered', version: '2.2.0', problem: problem('broker-declined') } }); await after(2000);
            out.msg = line('updBrokerMsg'); out.rests = state('updBrokerGo'); $('updBrokerGo').onclick();
            await after(29000); out.still = $('updBrokerGo').disabled; await after(1000); out.ready = state('updBrokerGo');
            out.writes = calls.filter((c) => c.method !== 'GET').length;
            """);
        Assert.Equal("""["You declined the Windows request, the old helper works on. Press the button again to update it","msg bad"]""", r.GetProperty("msg").GetRawText());
        Assert.Equal("""{"shown":true,"text":"","enabled":false}""", r.GetProperty("rests").GetRawText());   // its words come from data-i18n
        Assert.True(r.GetProperty("still").GetBoolean());
        Assert.True(r.GetProperty("ready").GetProperty("enabled").GetBoolean());
        Assert.Equal(0, r.GetProperty("writes").GetInt32());
    }

    [Fact]
    public void BrokerManual_ShowsTheCommandOnceWithACopyButton()
    {
        var r = Run("view({ broker: { state: 'manual', version: null, problem: problem('broker-manual') } })", """
            out.name = $('updBrokerName').textContent; out.go = $('updBrokerGo').hidden; out.msg = $('updBrokerMsg').textContent; out.cmd = state('updCmdText');
            await $('updCmdCopy').onclick(); out.copied = copied;
            """);
        Assert.Equal("The administrator helper is out of date", r.GetProperty("name").GetString());
        Assert.True(r.GetProperty("go").GetBoolean());
        Assert.Equal("This helper cannot update itself. Run as administrator in the unpacked release folder:", r.GetProperty("msg").GetString());
        Assert.Equal("pwsh -NoProfile -File install.ps1 -Broker -Apply", Text(r, "cmd"));
        Assert.Equal("""["pwsh -NoProfile -File install.ps1 -Broker -Apply"]""", r.GetProperty("copied").GetRawText());
    }
}
