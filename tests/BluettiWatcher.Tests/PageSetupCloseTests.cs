using System.Globalization;

namespace BluettiWatcher.Tests;

/// <summary>
/// The setup card closes on the saved station's first reading: one newer than the service's last at the save, never the old
/// station's. Both times are the service's, so a page on a device with another clock closes it the same.
/// </summary>
public sealed class PageSetupCloseTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(10)]    // the page's device is ten minutes ahead of the service
    [InlineData(-10)]   // and ten minutes behind it
    public void SetupPaint_ReadingTakenBeforeTheSave_CardStaysOpenUntilANewerOne(int pageAheadMin)
    {
        var r = PageSetupTests.Run("""
            answer('GET /api/health', health('setup'));
            answer('GET /api/reading-sources', sources({ id: 'bluetooth', enabled: true, available: false, problem: { code: 'no-station', text: 'no mac' } },
              { id: 'cloud', enabled: false, available: false, problem: { code: 'signed-out', text: 'no token' } }));
            """, string.Create(CultureInfo.InvariantCulture, $"const service = Date.now() - ({pageAheadMin}) * 60000;") + """
            (async () => {
              await srcReady;
              const at = (sec) => new Date(service + sec * 1000).toISOString();
              lastNow = { last: { at: at(-120) } };
              answer('PUT /api/setup/station', { status: 200, body: { address: 'AA:BB:CC:DD:EE:01', model: 'AC200M' } });
              // the old station's reading taken a minute before the save: the service's last, not on the page yet; in Kyiv's offset
              const old = at(-60 + 7200).replace('Z', '+02:00'), on = health('on');
              on.body.lastAcceptedAt = old;
              answer('GET /api/health', on);
              await setupSave({ address: 'AA:BB:CC:DD:EE:01' }, 'AC200M');
              lastNow = { last: { at: old } };
              setupPaint();
              const out = { old: !$('setupCard').hidden };
              lastNow = { last: { at: at(5) } };
              setupPaint();
              out.fresh = !$('setupCard').hidden;
              console.log(JSON.stringify(out));
            })();
            """);
        Assert.Equal("""{"old":true,"fresh":false}""", r.GetRawText());
    }
}
