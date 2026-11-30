namespace BluettiWatcher.Tests;

/// <summary>
/// The source card says the cloud's state once: its switch row, when the service lists the cloud as a source; the title's chip
/// and the line under the buttons never repeat it. Run in Jint over the page's own blocks (<see cref="PageSetupTests.Run"/>).
/// </summary>
public sealed class PageCloudStateOnceTests
{
    [Fact]
    public void SrcCard_CloudListedAsASource_SaysItsStateOnlyInItsRow()
    {
        var r = PageSetupTests.Run("""
            answer('GET /api/health', health('on'));
            answer('GET /api/reading-sources', sources({ id: 'cloud', enabled: true, available: true, problem: null }));
            const cloud = (state, until, signIn) => ({ status: 200, body: { readingSource: 'auto', readingSourceFrom: 'default', cloud: { state, until: until || null }, signIn: { state: signIn || 'idle', message: '' } } });
            answer('GET /api/cloud', cloud('ok'));
            """, """
            (async () => {
              await srcReady;
              const settle = async () => { for (let i = 0; i < 30; i++) await null; };
              const src = (enabled, code) => sources({ id: 'cloud', enabled, available: !code, problem: code ? { code, text: 'the service text' } : null });
              const look = async (c, s) => {
                answer('GET /api/cloud', c); answer('GET /api/reading-sources', s);
                await loadCloud(); await srcLoad(); await settle();
                const once = [$('cloudChip').hidden, $('cloudLine').textContent, ...$('srcSwitches').children[0].children.slice(1).map((x) => x.textContent)];
                await loadCloud(); await settle();   // the cloud's own minute after it changes nothing
                return $('cloudChip').hidden === once[0] && $('cloudLine').textContent === once[1] ? once.join('|') : 'repainted';
              };
              const until = new Date(2030, 0, 2, 3, 4).toISOString();
              console.log(JSON.stringify({
                ok: await look(cloud('ok', until), src(true, '')),
                out: await look(cloud('signed-out'), src(true, 'signed-out')),
                again: await look(cloud('sign-in-needed'), src(true, 'sign-in-needed')),
                error: await look(cloud('error'), src(true, '')),
                device: await look(cloud('error'), src(true, 'no-device')),
                off: await look(cloud('off'), src(false, 'signed-out')),
                failed: await look(cloud('signed-out', null, 'failed'), src(true, 'signed-out')),
              }));
            })();
            """, cloudCard: true);
        string S(string k) => r.GetProperty(k).GetString()!;
        Assert.Equal("true|cloudTipOk{\"d\":\"02.01.2030 03:04\"}|srcReady|", S("ok"));   // until when is a fact of its own
        Assert.Equal("true||srcCannotRead|sp_signed_out", S("out"));
        Assert.Equal("true||srcCannotRead|sp_sign_in_needed", S("again"));
        Assert.Equal("true|cloudTipError|srcReady|", S("error"));   // a source that can read: only the line knows the last read failed
        Assert.Equal("true||srcCannotRead|sp_no_device", S("device"));
        Assert.Equal("true||srcStateOff|", S("off"));
        Assert.Equal("true|cloudSignInFailed|srcCannotRead|sp_signed_out", S("failed"));   // what the sign-in just did is not the state
    }
}
