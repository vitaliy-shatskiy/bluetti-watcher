namespace BluettiWatcher.Tests;

/// <summary>Sign out shows only while a token is held: a switched-off cloud reports "off" either way, its source's problem tells.</summary>
public sealed class PageSignOutTests
{
    [Fact]
    public void PaintCloud_CloudOff_SignOutOnlyWithAToken()
    {
        var r = PageSetupTests.Run("""
            const off = { status: 200, body: { readingSource: 'auto', readingSourceFrom: 'page', cloud: { state: 'off', until: null }, signIn: { state: 'idle' } } };
            const listed = (problem) => sources({ id: 'bluetooth', enabled: true, available: true, problem: null }, { id: 'cloud', enabled: false, available: false, problem });
            answer('GET /api/health', health('on'));
            answer('GET /api/reading-sources', listed({ code: 'signed-out', text: 'no token' }));
            answer('GET /api/cloud', off);
            answer('POST /api/cloud/sign-out', off);
            """, """
            (async () => {
              const settle = async () => { for (let i = 0; i < 30; i++) await null; };
              const shown = () => !$('cloudSignOut').parentNode.hidden;
              await srcReady; await loadCloud(); await settle();
              const out = { noToken: shown() };
              answer('GET /api/reading-sources', listed(null));
              await srcLoad();
              out.token = shown();
              answer('GET /api/reading-sources', listed({ code: 'signed-out', text: 'no token' }));
              await $('cloudSignOut').onclick(); await settle();
              out.signedOut = shown();
              console.log(JSON.stringify(out));
            })();
            """, cloudCard: true);
        Assert.Equal("""{"noToken":false,"token":true,"signedOut":false}""", r.GetRawText());
    }
}
