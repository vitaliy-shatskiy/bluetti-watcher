using System.Text.RegularExpressions;

namespace BluettiWatcher.Tests;

/// <summary>
/// The reading-source card (design.md §4 Reading sources): one labelled switch per source of GET /api/reading-sources in place
/// of the three source buttons, its state and its problem in the page's words, "Use config" kept, "Change station" opening the
/// setup card. Run in Jint over the page's own block (<see cref="PageSetupTests.Run"/>).
/// </summary>
public sealed class PageSourceSwitchTests
{
    [Fact]
    public void Source_card_holds_a_switch_per_source_use_config_and_change_station()
    {
        string page = PageI18nTests.Page();
        int card = page.IndexOf("id=\"srcCard\"", StringComparison.Ordinal), cardEnd = page.IndexOf("<div class=\"card\"><details>", StringComparison.Ordinal);
        Assert.True(card >= 0 && cardEnd > card, "the source card is not where the test reads it");
        string src = page[card..cardEnd];
        Assert.DoesNotContain("id=\"srcSeg\"", page, StringComparison.Ordinal);   // the three buttons are gone
        Assert.Contains("<div id=\"srcSwitches\" role=\"group\" data-i18n-aria=\"srcAria\"></div>", src, StringComparison.Ordinal);
        Assert.Contains("<button id=\"srcReset\" data-i18n=\"srcUseConfig\"", src, StringComparison.Ordinal);
        Assert.Contains("<button id=\"srcChange\" data-i18n=\"setupChange\"></button>", src, StringComparison.Ordinal);
        Assert.Contains("id=\"srcMsg\" role=\"status\" aria-live=\"polite\" hidden", src, StringComparison.Ordinal);
        // Use config clears the page's choice and the switches are read again
        Assert.Matches(new Regex(@"\$\('srcReset'\)\.onclick = .*readingSource: 'config'.*srcLoad\(\)"), page);

        var r = PageSetupTests.Run("""
            const BT = { id: 'bluetooth', enabled: true, available: false, problem: { code: 'no-station', text: 'mac is missing in config.json' } };
            const CLOUD_OFF = { id: 'cloud', enabled: false, available: false, problem: { code: 'signed-out', text: 'no token: sign in' } };
            const CLOUD_ON = { id: 'cloud', enabled: true, available: true, problem: null };
            answer('GET /api/health', health('on'));
            answer('GET /api/reading-sources', sources(BT, CLOUD_OFF));
            """, """
            (async () => {
              await srcReady;
              const sw = () => $('srcSwitches').children.map((row) => {
                const lab = row.children[0], input = lab.children[0];
                return { label: lab.tag, input: input.tag + ':' + input.type + ':' + input.getAttribute('role'), name: lab.children[1].textContent, on: input.checked, disabled: input.disabled,
                  state: row.children[1].textContent, kind: row.children[1].className, problem: row.children[2].textContent };
              });
              const out = { card: !$('srcCard').hidden, first: sw(), setup: !$('setupCard').hidden };
              // switching the cloud on: refused in the service's code, the switch back where it was
              answer('PUT /api/reading-sources/cloud', { status: 400, body: { code: 'source-unknown', text: 'no such source' } });
              let input = $('srcSwitches').children[1].children[0].children[0];
              input.checked = true; let p = input.onchange();
              out.during = sw(); out.again = input.onchange();   // a second change while one is out sends nothing
              await p;
              out.refused = { sw: sw(), msg: $('srcMsg').textContent, hidden: $('srcMsg').hidden };
              answer('PUT /api/reading-sources/cloud', sources(BT, CLOUD_ON));
              answer('GET /api/reading-sources', sources(BT, CLOUD_ON));
              input = $('srcSwitches').children[1].children[0].children[0];
              input.checked = true; await input.onchange();
              out.saved = { sw: sw(), msgHidden: $('srcMsg').hidden, loads, cloudLoads };
              // a problem code the page does not know: its own words, never the service's English
              answer('GET /api/reading-sources', sources({ id: 'bluetooth', enabled: true, available: false, problem: { code: 'new-problem', text: 'the service text' } }, CLOUD_ON));
              await srcLoad(); out.unknown = sw()[0].problem;
              // Change station: the setup card opens, scrolled to, its search focused, and closes again
              $('srcChange').click();
              out.change = { card: !$('setupCard').hidden, close: !$('setupClose').hidden, focused: $('setupFind').focused, scrolled: $('setupCard').scrolled };
              $('setupClose').click(); out.closed = !$('setupCard').hidden;
              out.puts = calls.filter((c) => c.method === 'PUT').map((c) => [c.url, c.station, c.body]);
              console.log(JSON.stringify(out));
            })();
            """);

        Assert.True(r.GetProperty("card").GetBoolean());
        Assert.False(r.GetProperty("setup").GetBoolean());   // sources: on, nothing asked: no setup card
        static string Row(System.Text.Json.JsonElement s) =>
            $"{s.GetProperty("label").GetString()}|{s.GetProperty("input").GetString()}|{s.GetProperty("name").GetString()}|{s.GetProperty("on").GetBoolean()}|{s.GetProperty("disabled").GetBoolean()}|{s.GetProperty("state").GetString()}|{s.GetProperty("kind").GetString()}|{s.GetProperty("problem").GetString()}";
        string[] Rows(System.Text.Json.JsonElement e) => [.. e.EnumerateArray().Select(Row)];
        Assert.Equal(["label|input:checkbox:switch|src_bluetooth|True|False|sp_no_station|sst dim|", "label|input:checkbox:switch|src_cloud|False|False|srcStateOff|sst dim|"], Rows(r.GetProperty("first")));
        // while saving: the switch shows the asked state, every switch waits
        Assert.Equal(["label|input:checkbox:switch|src_bluetooth|True|True|sp_no_station|sst dim|", "label|input:checkbox:switch|src_cloud|True|True|setupSaving|sst|"], Rows(r.GetProperty("during")));
        var refused = r.GetProperty("refused");
        Assert.Equal(["label|input:checkbox:switch|src_bluetooth|True|False|sp_no_station|sst dim|", "label|input:checkbox:switch|src_cloud|False|False|srcStateOff|sst dim|"], Rows(refused.GetProperty("sw")));
        Assert.Equal(("err_source_unknown", false), (refused.GetProperty("msg").GetString(), refused.GetProperty("hidden").GetBoolean()));
        var saved = r.GetProperty("saved");
        Assert.Equal("label|input:checkbox:switch|src_cloud|True|False|srcReady|sst ok|", Rows(saved.GetProperty("sw"))[1]);
        Assert.True(saved.GetProperty("msgHidden").GetBoolean());
        Assert.Equal(1, saved.GetProperty("loads").GetInt32());   // the readings are asked anew
        Assert.True(saved.GetProperty("cloudLoads").GetInt32() >= 1);   // and the card's Use config with them
        Assert.Equal("sp_other", r.GetProperty("unknown").GetString());
        var change = r.GetProperty("change");
        Assert.Equal((true, true, 1, 1), (change.GetProperty("card").GetBoolean(), change.GetProperty("close").GetBoolean(), change.GetProperty("focused").GetInt32(), change.GetProperty("scrolled").GetInt32()));
        Assert.False(r.GetProperty("closed").GetBoolean());
        var puts = r.GetProperty("puts").EnumerateArray().Select(p => $"{p[0].GetString()} {p[1].GetString()} {p[2].GetString()}").ToList();
        Assert.Equal(["/api/reading-sources/cloud 1 {\"enabled\":true}", "/api/reading-sources/cloud 1 {\"enabled\":true}"], puts);

        // every source and problem code the service sends has its words in both languages
        var (en, uk) = PageI18nTests.Dictionaries(page.Replace("\r\n", "\n", StringComparison.Ordinal));
        string[] keys = ["srcAria", "srcUseConfig", "setupChange", "srcReady", "srcCannotRead", "srcStateOff", "sp_other",
            "src_" + Io.SourceModule.BluetoothId, "src_" + Io.SourceModule.CloudId,
            "sp_" + PageCodes.SourceNoStation.Replace('-', '_'), "sp_" + PageCodes.SourceNotReadable.Replace('-', '_'), "sp_signed_out"];
        foreach (string k in keys)
            Assert.True(en.Contains(k) && uk.Contains(k), k);
    }

    [Fact]
    public void SrcPaintSwitches_ChosenStationNotAnswering_StaysCannotRead()
    {
        var r = PageSetupTests.Run("""
            answer('GET /api/health', health('on'));
            answer('GET /api/reading-sources', sources({ id: 'bluetooth', enabled: true, available: false, problem: { code: 'no-answer', text: 'the station did not answer' } }));
            """, """
            (async () => {
              await srcReady;
              const row = $('srcSwitches').children[0];
              console.log(JSON.stringify([row.children[1].textContent, row.children[1].className, row.children[2].textContent]));
            })();
            """);
        Assert.Equal("""["srcCannotRead","sst warn","sp_other"]""", r.GetRawText());
    }

    [Fact]
    public void SrcPaintSwitches_StationChosenWithoutAnAddress_SaysSoInGreyNotNoStation()
    {
        var r = PageSetupTests.Run("""
            answer('GET /api/health', health('on'));
            answer('GET /api/reading-sources', sources({ id: 'bluetooth', enabled: true, available: false, problem: { code: 'no-address', text: 'mac is not set' } }));
            """, """
            (async () => {
              await srcReady;
              const row = $('srcSwitches').children[0];
              console.log(JSON.stringify([row.children[1].textContent, row.children[1].className, row.children[2].textContent]));
            })();
            """);
        Assert.Equal("""["sp_no_address","sst dim",""]""", r.GetRawText());
        var (en, uk) = PageI18nTests.Dictionaries(PageI18nTests.Page().Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.True(en.Contains("sp_no_address") && uk.Contains("sp_no_address"));
    }

    [Fact]
    public void SetupPaint_StationSaved_StaysUntilItsFirstReadingThenCloses()
    {
        var r = PageSetupTests.Run("""
            answer('GET /api/health', health('setup'));
            answer('GET /api/reading-sources', sources({ id: 'bluetooth', enabled: true, available: false, problem: { code: 'no-station', text: 'no mac' } },
              { id: 'cloud', enabled: true, available: true, problem: null }));
            answer('PUT /api/setup/station', { status: 200, body: { address: '', model: 'AC200PL' } });
            """, """
            (async () => {
              await srcReady;
              // a reading from before the pick (Change station on a running service) is not the new station's
              lastNow = { last: { at: '2026-11-30T00:00:00Z' } };
              answer('GET /api/health', health('on'));
              await setupSave({}, 'AC200PL');
              setupPaint();
              const out = { saved: [!$('setupCard').hidden, $('setupMsg').textContent] };
              lastNow = { last: { at: '2026-11-30T00:01:00Z' } };
              setupPaint();
              out.read = !$('setupCard').hidden;
              console.log(JSON.stringify(out));
            })();
            """);
        Assert.Equal("""{"saved":[true,"setupSaved"],"read":false}""", r.GetRawText());
    }

    [Fact]
    public void SrcReset_Text_SaysItGoesBackToTheDefaultSourceWithoutNamingAFile()
    {
        string page = PageI18nTests.Page().Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] texts = [.. page.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("srcUseConfig", StringComparison.Ordinal))];
        Assert.Equal(4, texts.Length);   // the label and its tip in both languages
        Assert.All(texts, s => Assert.DoesNotContain("file", s, StringComparison.OrdinalIgnoreCase));
        Assert.All(texts, s => Assert.DoesNotContain("файл", s, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SrcSwitch_FocusedSwitchToggled_KeepsTheKeyboardOnThatSource()
    {
        // The browser as the fake DOM leaves it out: a removed element loses the focus, a disabled one takes none.
        var r = PageSetupTests.Run("""
            const BT = { id: 'bluetooth', enabled: true, available: true, problem: null };
            answer('GET /api/health', health('on'));
            answer('GET /api/reading-sources', sources(BT, { id: 'cloud', enabled: false, available: true, problem: null }));
            const make = document.createElement;
            document.createElement = (tag) => { const e = make(tag), f = e.focus; e.focus = function () { if (!this.disabled) f.call(this); }; return e; };
            const box = $('srcSwitches'), fill = box.replaceChildren;
            box.replaceChildren = function (...c) { if (this.children.some((row) => row.children[0].children[0] === document.activeElement)) document.activeElement = null; fill.apply(this, c); };
            """, """
            (async () => {
              await srcReady;
              const input = (i) => $('srcSwitches').children[i].children[0].children[0], on = (i) => document.activeElement === input(i);
              const toggle = async (i) => { answer('PUT /api/reading-sources/cloud', sources(BT, { id: 'cloud', enabled: true, available: true, problem: null })); const x = input(i); x.checked = !x.checked; await x.onchange(); };
              input(1).focus(); await toggle(1);
              const out = { kept: on(1) };
              document.activeElement = null; await toggle(1);
              out.unfocused = document.activeElement === null;   // no switch had the keyboard: none takes it
              console.log(JSON.stringify(out));
            })();
            """);
        Assert.True(r.GetProperty("kept").GetBoolean());
        Assert.True(r.GetProperty("unfocused").GetBoolean());
    }

    [Fact]
    public void SrcPaintSwitches_NoDeviceAndSignInNeeded_ShowTheirOwnText()
    {
        // "sign-in-needed" is the cloud state's own value code (PageCodes.Values), as "signed-out" is
        string[] codes = [PageCodes.SourceNoDevice, "sign-in-needed"];
        Assert.Contains("sign-in-needed", PageCodes.Values);
        var r = PageSetupTests.Run($$"""
            answer('GET /api/health', health('setup'));
            answer('GET /api/reading-sources', sources(...{{System.Text.Json.JsonSerializer.Serialize(codes)}}.map((code) => ({ id: 'cloud', enabled: true, available: false, problem: { code, text: 'the service text' } }))));
            """, """
            (async () => {
              await srcReady;
              console.log(JSON.stringify($('srcSwitches').children.map((row) => row.children[2].textContent)));
            })();
            """);
        Assert.Equal(codes.Select(c => "sp_" + c.Replace('-', '_')), r.EnumerateArray().Select(e => e.GetString()));
        var (en, uk) = PageI18nTests.Dictionaries(PageI18nTests.Page().Replace("\r\n", "\n", StringComparison.Ordinal));
        foreach (string c in codes)
            Assert.True(en.Contains("sp_" + c.Replace('-', '_')) && uk.Contains("sp_" + c.Replace('-', '_')), c);
    }
}
