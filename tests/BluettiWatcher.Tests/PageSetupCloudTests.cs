namespace BluettiWatcher.Tests;

/// <summary>
/// The setup card's list of the cloud account's stations (design.md §4 First-run setup, docs/api.md Setup), run in Jint over
/// the page's own reading-sources block (<see cref="PageSetupTests.Run"/>).
/// </summary>
public sealed class PageSetupCloudTests
{
    [Fact]
    public void Setup_card_lists_the_accounts_models_and_saves_the_picked_one_with_every_state_shown()
    {
        // markup: the account's list sits in the setup card under the scan's list, hidden until asked
        string page = PageI18nTests.Page();
        int card = page.IndexOf("id=\"setupCard\"", StringComparison.Ordinal), top = page.IndexOf("<div class=\"top\">", StringComparison.Ordinal);
        string setup = page[card..top];
        int scan = setup.IndexOf("<ul id=\"setupList\"", StringComparison.Ordinal), box = setup.IndexOf("<div id=\"setupCloudBox\" hidden>", StringComparison.Ordinal);
        Assert.True(scan >= 0 && box > scan, "the account's list is not under the scan's list in the setup card");
        Assert.Contains("id=\"setupCloudMsg\" role=\"status\" aria-live=\"polite\"", setup, StringComparison.Ordinal);
        Assert.Contains("<ul id=\"setupCloudList\" class=\"slist cl\"></ul>", setup, StringComparison.Ordinal);

        var r = PageSetupTests.Run("""
            answer('GET /api/health', health('setup'));
            answer('GET /api/reading-sources', sources({ id: 'bluetooth', enabled: true, available: false, problem: { code: 'no-station', text: 'no mac' } },
              { id: 'cloud', enabled: true, available: false, problem: { code: 'no-device', text: 'no AC200PL' } }));
            """, """
            (async () => {
              await srcReady;
              const settle = async () => { for (let i = 0; i < 30; i++) await null; };
              const asks = () => calls.filter((c) => c.url === '/api/setup/cloud-devices').map((c) => c.method + ' ' + c.station);
              const state = () => ({ shown: !$('setupCloudBox').hidden, text: $('setupCloudMsg').textContent, kind: $('setupCloudMsg').className,
                rows: $('setupCloudList').children.map((li) => li.children.map((c) => c.tag === 'button' ? 'button:' + c.textContent + ':' + c.disabled : c.textContent)),
                html: $('setupCloudList').children.map((li) => li.innerHTML).join('') });
              const out = { signedOut: { ...state(), asks: asks().length } };
              // signed in: asked at once, loading shown within the paint, then one row per model
              cloudNow = { signIn: { state: 'idle' }, cloud: { state: 'ok' } };
              answer('POST /api/setup/cloud-devices', { status: 200, body: { models: ['AC180', '<b>Z1000</b>'], state: 'ok' } });
              setupPaint();
              out.loading = state();
              await settle();
              out.listed = state();
              setupPaint(); await settle();
              out.asks = asks();
              // one click: refused in the service's words, the list stays; then saved
              answer('PUT /api/setup/station', { status: 400, body: { code: 'station-not-listed', text: 'not listed' } });
              let li = $('setupCloudList').children[1]; await li.children[li.children.length - 1].click();
              out.refused = { ...state(), msg: $('setupMsg').textContent, msgKind: $('setupMsg').className };
              answer('PUT /api/setup/station', { status: 200, body: { address: '', model: '<b>Z1000</b>' } });
              answer('GET /api/health', health('on'));
              li = $('setupCloudList').children[1]; await li.children[li.children.length - 1].click();
              await settle();
              out.saved = { msg: $('setupMsg').textContent, ...state() };
              out.puts = calls.filter((c) => c.method === 'PUT').map((c) => c.body);
              // Change station asks again: an account with no station, then one that fails, then the service down
              for (const [k, a] of [['none', { status: 200, body: { models: [], state: 'ok' } }], ['failed', { status: 200, body: { models: [], state: 'failed' } }], ['down', { fail: true }]]) {
                answer('POST /api/setup/cloud-devices', a);
                $('srcChange').onclick(); await settle();
                out[k] = state();
              }
              // signed out: no list, no ask
              const before = asks().length;
              cloudNow = { signIn: { state: 'idle' }, cloud: { state: 'signed-out' } };
              $('srcChange').onclick(); await settle();
              out.out = { ...state(), asks: asks().length - before };
              console.log(JSON.stringify(out));
            })();
            """);

        Assert.False(r.GetProperty("signedOut").GetProperty("shown").GetBoolean());
        Assert.Equal(0, r.GetProperty("signedOut").GetProperty("asks").GetInt32());
        Assert.Equal((true, "setupCloudLoading"), (r.GetProperty("loading").GetProperty("shown").GetBoolean(), r.GetProperty("loading").GetProperty("text").GetString()));
        var listed = r.GetProperty("listed");
        Assert.Equal(("setupCloudTitle", "note"), (listed.GetProperty("text").GetString(), listed.GetProperty("kind").GetString()));
        Assert.Equal("""[["AC180","button:setupUse:false"],["<b>Z1000</b>","button:setupUse:false"]]""", listed.GetProperty("rows").GetRawText());
        Assert.Equal("", listed.GetProperty("html").GetString());   // a model is text, never markup
        Assert.Equal(["POST 1"], r.GetProperty("asks").EnumerateArray().Select(e => e.GetString()));   // a repaint asks nothing more

        var refused = r.GetProperty("refused");
        Assert.Equal(("err_station_not_listed", "note bad", 2), (refused.GetProperty("msg").GetString(), refused.GetProperty("msgKind").GetString(), refused.GetProperty("rows").GetArrayLength()));
        var saved = r.GetProperty("saved");
        Assert.Equal(("setupSaved", false), (saved.GetProperty("msg").GetString(), saved.GetProperty("shown").GetBoolean()));
        // the body carries the model alone: no address
        Assert.Equal(["{\"model\":\"<b>Z1000</b>\"}", "{\"model\":\"<b>Z1000</b>\"}"], r.GetProperty("puts").EnumerateArray().Select(e => e.GetString()));

        foreach (var (k, text, kind) in new[] { ("none", "setupCloudNone", "note"), ("failed", "setupCloudFailed", "note bad"), ("down", "setupCloudFailed", "note bad") })
        {
            var s = r.GetProperty(k);
            Assert.Equal((true, text, kind, 0), (s.GetProperty("shown").GetBoolean(), s.GetProperty("text").GetString(), s.GetProperty("kind").GetString(), s.GetProperty("rows").GetArrayLength()));
        }
        Assert.Equal((false, 0), (r.GetProperty("out").GetProperty("shown").GetBoolean(), r.GetProperty("out").GetProperty("asks").GetInt32()));

        // every text of the list in both languages
        var (en, uk) = PageI18nTests.Dictionaries(page.Replace("\r\n", "\n", StringComparison.Ordinal));
        foreach (string k in new[] { "setupCloudTitle", "setupCloudLoading", "setupCloudNone", "setupCloudFailed", "err_station_not_listed" })
            Assert.True(en.Contains(k) && uk.Contains(k), k);
    }

    [Fact]
    public void Css_CloudAccountTryAgain_IsAsWideAsItsText()
    {
        Assert.Matches(@"(?m)^#setupCloudBox \.seg\{[^}]*width:fit-content", PageI18nTests.Page());
    }

    [Fact]
    public void Account_list_follows_the_cloud_cards_sign_in_and_sign_out_at_once()
    {
        var r = PageSetupTests.Run("""
            let letCloud; const held = new Promise((ok) => { letCloud = ok; });
            const cloudAs = (state) => ({ readingSource: 'auto', readingSourceFrom: 'default', cloud: { state, until: null }, signIn: { state: 'idle' } });
            answer('GET /api/health', health('setup'));
            answer('GET /api/reading-sources', sources({ id: 'bluetooth', enabled: true, available: false, problem: { code: 'no-station', text: 'no mac' } },
              { id: 'cloud', enabled: true, available: false, problem: { code: 'no-device', text: 'no AC200PL' } }));
            answer('GET /api/cloud', { status: 200, body: cloudAs('ok'), held });
            answer('POST /api/setup/cloud-devices', { status: 200, body: { models: ['AC300'], state: 'ok' } });
            answer('POST /api/cloud/sign-out', { status: 200, body: cloudAs('signed-out') });
            """, """
            (async () => {
              const settle = async () => { for (let i = 0; i < 30; i++) await null; };
              const state = () => ({ shown: !$('setupCloudBox').hidden, rows: $('setupCloudList').children.length,
                asks: calls.filter((c) => c.url === '/api/setup/cloud-devices').length });
              await srcReady; await settle();
              const out = { before: state() };
              // the cloud card's answer comes after the setup card's: the list is asked then, not on the next minute
              letCloud(); await settle();
              out.arrived = state();
              // Sign out on the cloud card: the list goes with it
              await $('cloudSignOut').onclick(); await settle();
              out.signedOut = state();
              console.log(JSON.stringify(out));
            })();
            """, cloudCard: true);

        Assert.Equal("""{"shown":false,"rows":0,"asks":0}""", r.GetProperty("before").GetRawText());
        Assert.Equal("""{"shown":true,"rows":1,"asks":1}""", r.GetProperty("arrived").GetRawText());
        Assert.False(r.GetProperty("signedOut").GetProperty("shown").GetBoolean());
    }

    [Fact]
    public void Sign_in_button_is_hidden_while_signed_in_and_back_after_sign_out()
    {
        var r = PageSetupTests.Run("""
            let letCloud; const held = new Promise((ok) => { letCloud = ok; });
            const cloudAs = (state) => ({ readingSource: 'auto', readingSourceFrom: 'default', cloud: { state, until: null }, signIn: { state: 'idle' } });
            answer('GET /api/health', health('setup'));
            answer('GET /api/reading-sources', sources({ id: 'bluetooth', enabled: true, available: false, problem: { code: 'no-station', text: 'no mac' } },
              { id: 'cloud', enabled: true, available: false, problem: { code: 'no-device', text: 'no AC200PL' } }));
            answer('GET /api/cloud', { status: 200, body: cloudAs('ok'), held });
            answer('POST /api/setup/cloud-devices', { status: 200, body: { models: ['AC300'], state: 'ok' } });
            answer('POST /api/cloud/sign-out', { status: 200, body: cloudAs('signed-out') });
            """, """
            (async () => {
              const settle = async () => { for (let i = 0; i < 30; i++) await null; };
              const shown = () => !$('setupCloud').parentNode.hidden;
              await srcReady; await settle();
              const out = { signedOut: shown() };
              letCloud(); await settle();
              out.signedIn = shown();
              await $('cloudSignOut').onclick(); await settle();
              out.afterSignOut = shown();
              console.log(JSON.stringify(out));
            })();
            """, cloudCard: true);

        Assert.Equal("""{"signedOut":true,"signedIn":false,"afterSignOut":true}""", r.GetRawText());
    }

    [Fact]
    public void PaintCloud_SignedOut_ShowsSignInOnlyAndSignOutFollowsTheStateAtOnce()
    {
        var r = PageSetupTests.Run("""
            const cloudAs = (state) => ({ readingSource: 'auto', readingSourceFrom: 'default', cloud: { state, until: null }, signIn: { state: 'idle' } });
            answer('GET /api/health', health('setup'));
            answer('GET /api/reading-sources', sources({ id: 'bluetooth', enabled: true, available: false, problem: { code: 'no-station', text: 'no mac' } },
              { id: 'cloud', enabled: true, available: false, problem: { code: 'signed-out', text: 'no token' } }));
            answer('GET /api/cloud', { status: 200, body: cloudAs('signed-out') }, { status: 200, body: cloudAs('ok') });
            answer('POST /api/setup/cloud-devices', { status: 200, body: { models: ['AC300'], state: 'ok' } });
            answer('POST /api/cloud/sign-out', { status: 200, body: cloudAs('signed-out') });
            """, """
            (async () => {
              const settle = async () => { for (let i = 0; i < 30; i++) await null; };
              const state = () => (!$('cloudSignIn').parentNode.hidden ? 'in' : '') + (!$('cloudSignOut').parentNode.hidden ? 'out' : '');
              await srcReady; await settle();
              const out = { signedOut: state() };
              await loadCloud(); await settle();
              out.signedIn = state();
              await $('cloudSignOut').onclick(); await settle();
              out.afterSignOut = state();
              console.log(JSON.stringify(out));
            })();
            """, cloudCard: true);

        Assert.Equal("""{"signedOut":"in","signedIn":"inout","afterSignOut":"in"}""", r.GetRawText());
    }

    [Fact]
    public void A_switched_off_cloud_signed_in_lists_the_account_and_the_pick_switches_the_cloud_on()
    {
        var r = PageSetupTests.Run("""
            answer('GET /api/health', health('setup'));
            answer('GET /api/reading-sources', sources({ id: 'bluetooth', enabled: true, available: false, problem: { code: 'no-station', text: 'no mac' } },
              { id: 'cloud', enabled: false, available: false, problem: { code: 'no-device', text: 'no AC200PL' } }));
            answer('GET /api/cloud', { status: 200, body: { readingSource: 'bluetooth', readingSourceFrom: 'page', cloud: { state: 'off', until: null }, signIn: { state: 'idle' } } });
            answer('POST /api/setup/cloud-devices', { status: 200, body: { models: ['AC300'], state: 'ok' } });
            answer('PUT /api/setup/station', { status: 200, body: { address: '', model: 'AC300' } });
            answer('PUT /api/reading-sources/cloud', sources({ id: 'cloud', enabled: true, available: true, problem: null }));
            """, """
            (async () => {
              const settle = async () => { for (let i = 0; i < 30; i++) await null; };
              const asks = () => calls.filter((c) => c.url === '/api/setup/cloud-devices').length;
              await srcReady; await settle();
              const out = { off: { shown: !$('setupCloudBox').hidden, rows: $('setupCloudList').children.length } };
              const li = $('setupCloudList').children[0]; await li.children[li.children.length - 1].click(); await settle();
              out.writes = calls.filter((c) => c.method === 'PUT').map((c) => c.url + ' ' + c.body);
              // switched off and signed out: nothing asked, nothing shown
              srcList = [{ id: 'cloud', enabled: false, available: false, problem: { code: 'signed-out', text: 'no token' } }];
              const before = asks();
              $('srcChange').onclick(); await settle();
              out.signedOut = { shown: !$('setupCloudBox').hidden, asks: asks() - before };
              console.log(JSON.stringify(out));
            })();
            """, cloudCard: true);

        Assert.Equal("""{"shown":true,"rows":1}""", r.GetProperty("off").GetRawText());
        Assert.Equal(["/api/setup/station {\"model\":\"AC300\"}", "/api/reading-sources/cloud {\"enabled\":true}"], r.GetProperty("writes").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("""{"shown":false,"asks":0}""", r.GetProperty("signedOut").GetRawText());
    }
}