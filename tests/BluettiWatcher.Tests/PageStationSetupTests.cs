namespace BluettiWatcher.Tests;

/// <summary>
/// One station setup: the setup card says why it is there and which way is the usual one, the reading source card hides its
/// copies of the card's actions while the card is open, a saved station that never sends a reading is named after two
/// minutes, a cloud account that could not be read is asked again with one click. Run in Jint over the page's own
/// reading-sources block (<see cref="PageSetupTests.Run"/>).
/// </summary>
public sealed class PageStationSetupTests
{
    private const string Routes = """
        answer('GET /api/health', health('setup'));
        answer('GET /api/reading-sources', sources({ id: 'bluetooth', enabled: true, available: false, problem: { code: 'no-station', text: 'no mac' } },
          { id: 'cloud', enabled: true, available: false, problem: { code: 'no-device', text: 'no AC200PL' } }));
        """;

    [Fact]
    public void SetupCard_SaysWhyItIsThereAndMarksBluetoothAsTheFirstWay()
    {
        string page = PageI18nTests.Page();
        int card = page.IndexOf("id=\"setupCard\"", StringComparison.Ordinal), top = page.IndexOf("<div class=\"top\">", StringComparison.Ordinal);
        string setup = page[card..top];
        int why = setup.IndexOf("data-i18n=\"setupWhy\"", StringComparison.Ordinal), find = setup.IndexOf("id=\"setupFind\"", StringComparison.Ordinal);
        Assert.True(why > 0 && find > why, "the card's one line is not above its buttons");
        Assert.Contains(".sact #setupFind{background:var(--accent);color:#fff}", page, StringComparison.Ordinal);
        // while the card is open the source card shows no second Change station or sign-in
        Assert.Contains("#setupCard:not([hidden])~#srcCard .seg:has(#srcChange,#cloudSignIn){display:none}", page, StringComparison.Ordinal);
        var (en, uk) = PageI18nTests.Dictionaries(page.Replace("\r\n", "\n", StringComparison.Ordinal));
        foreach (string k in new[] { "setupWhy", "setupRetry", "setupLateBt", "setupLateCloud" })
            Assert.True(en.Contains(k) && uk.Contains(k), k);
    }

    [Fact]
    public void SetupSave_NoReadingInTwoMinutes_SaysSoForTheWayTheStationIsRead()
    {
        var r = PageSetupTests.Run(Routes, """
            (async () => {
              await srcReady;
              const settle = async () => { for (let i = 0; i < 30; i++) await null; };
              const out = {};
              for (const [k, s, model] of [['cloud', {}, 'AC180'], ['bt', { address: 'AA:BB:CC:DD:EE:01' }, 'AC200PL']]) {
                answer('PUT /api/setup/station', { status: 200, body: { address: s.address || '', model } });
                answer('GET /api/health', health('setup'));
                await setupSave(s, model); await settle();
                setupPaint();
                const early = $('setupMsg').textContent;
                setupSavedAt -= 121000; setupPaint();
                out[k] = [early, $('setupMsg').textContent, $('setupMsg').className];
              }
              console.log(JSON.stringify(out));
            })();
            """);
        Assert.Equal("""["setupSaved","setupLateCloud","note bad"]""", r.GetProperty("cloud").GetRawText());
        Assert.Equal("""["setupSaved","setupLateBt","note bad"]""", r.GetProperty("bt").GetRawText());
    }

    [Fact]
    public void SetupSave_FirstReadingAfterTheLateLine_StillClosesTheCard()
    {
        var r = PageSetupTests.Run(Routes, """
            (async () => {
              await srcReady;
              answer('PUT /api/setup/station', { status: 200, body: { address: '', model: 'AC180' } });
              answer('GET /api/health', health('on'));
              await setupSave({}, 'AC180');
              setupSavedAt -= 121000; setupPaint();
              const out = { late: [$('setupMsg').textContent, $('setupCard').hidden] };
              lastNow = { last: { at: '2026-11-30T00:00:00Z' } }; setupPaint();
              out.read = $('setupCard').hidden;
              console.log(JSON.stringify(out));
            })();
            """);
        Assert.Equal("""["setupLateCloud",false]""", r.GetProperty("late").GetRawText());
        Assert.True(r.GetProperty("read").GetBoolean());
    }

    [Fact]
    public void SetupAccount_ReadFailed_TryAgainAsksOnceMore()
    {
        var r = PageSetupTests.Run(Routes, """
            (async () => {
              await srcReady;
              const settle = async () => { for (let i = 0; i < 30; i++) await null; };
              const asks = () => calls.filter((c) => c.url === '/api/setup/cloud-devices').length;
              const retry = () => $('setupCloudBox').children.find((c) => c.className === 'seg').children[0];
              cloudNow = { signIn: { state: 'idle' }, cloud: { state: 'ok' } };
              answer('POST /api/setup/cloud-devices', { status: 200, body: { models: [], state: 'failed' } }, { status: 200, body: { models: ['AC180'], state: 'ok' } });
              setupPaint(); await settle();
              const out = { failed: [retry().parentNode.hidden, retry().textContent, asks()] };
              retry().click(); await settle();
              out.ok = [retry().parentNode.hidden, asks(), $('setupCloudList').children.length];
              console.log(JSON.stringify(out));
            })();
            """);
        Assert.Equal("""[false,"setupRetry",1]""", r.GetProperty("failed").GetRawText());
        Assert.Equal("[true,2,1]", r.GetProperty("ok").GetRawText());
    }
}
