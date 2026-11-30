using System.Text.RegularExpressions;

namespace BluettiWatcher.Tests;

/// <summary>
/// Every source switched off (design.md §4, /api/health sources: off): the header names that state in one chip, the battery
/// tiles show no data, no stale chip counts up, and the page says the automatic eco and hibernate do not act. Run in Jint
/// over the page's own block (<see cref="PageSetupTests.Run"/>).
/// </summary>
public sealed partial class PageNoStationTests
{
    [GeneratedRegex(@"^\s+srcOffNote:\s""([^""]*)""", RegexOptions.Multiline)]
    private static partial Regex OffNote();

    [Fact]
    public void All_off_shows_one_chip_no_stale_chip_and_says_automation_is_off()
    {
        string page = PageI18nTests.Page().Replace("\r\n", "\n", StringComparison.Ordinal);
        // markup: the chip among the header's chips, the sentence in the source card
        Assert.Contains("<span class=\"chip\" id=\"srcOffChip\" hidden><i></i><span></span></span>", page, StringComparison.Ordinal);
        Assert.Contains("<div class=\"note\" id=\"srcOffLine\" hidden data-i18n=\"srcOffNote\"></div>", page, StringComparison.Ordinal);
        // every paint of the readings ends with the no-station state over it
        Assert.Matches(new Regex(@"render\(\{ \.\.\.lastNow, rows: lastRows \}\);\s*srcPaintOff\(\);\s*\}$"), PageI18nTests.FunctionText(page, "show"));

        var r = PageSetupTests.Run("""
            const ON = [{ id: 'bluetooth', enabled: true, available: true, problem: null }, { id: 'cloud', enabled: true, available: true, problem: null }];
            const OFF = [{ id: 'bluetooth', enabled: false, available: true, problem: null }, { id: 'cloud', enabled: false, available: true, problem: null }];
            answer('GET /api/health', health('on'));
            answer('GET /api/reading-sources', sources(...ON));
            """, """
            (async () => {
              await srcReady;
              lastNow = {};   // readings are on the page
              show();
              const CHIPS = ['gridChip', 'ecoChip', 'planChip', 'staleChip', 'srcOffChip', 'maxChip', 'noteChip'];
              const state = () => ({ chips: CHIPS.filter((id) => !$(id).hidden), chip: $('srcOffChip').lastChild.textContent, tip: $('srcOffChip').title,
                pct: $('pct').innerHTML, tiles: ['load', 'left', 'volt', 'reach'].map((id) => $(id).innerHTML), subs: ['wh', 'trend', 'loadSub', 'leftSub', 'voltSub'].map((id) => $(id).textContent),
                line: !$('srcOffLine').hidden, setup: !$('setupCard').hidden, shows });
              const out = { on: state() };
              // the last switch goes off: the service answers sources: off
              answer('PUT /api/reading-sources/cloud', sources(...OFF));
              answer('GET /api/reading-sources', sources(...OFF));
              answer('GET /api/health', health('off'));
              const input = $('srcSwitches').children[1].children[0].children[0];
              input.checked = false; await input.onchange();
              out.off = state();
              show(); out.repainted = state();   // the minute's repaint brings the old reading back: the state stays over it
              // a switch on again: the chip goes, the readings are painted again
              answer('GET /api/reading-sources', sources(...ON));
              answer('GET /api/health', health('on'));
              await srcLoad();
              out.back = state();
              console.log(JSON.stringify(out));
            })();
            """);

        var on = r.GetProperty("on");
        Assert.Equal(["gridChip", "staleChip", "maxChip"], on.GetProperty("chips").EnumerateArray().Select(e => e.GetString()));   // the stub's old reading
        Assert.False(on.GetProperty("line").GetBoolean());
        foreach (string k in new[] { "off", "repainted" })
        {
            var off = r.GetProperty(k);
            Assert.Equal(["srcOffChip"], off.GetProperty("chips").EnumerateArray().Select(e => e.GetString()));   // one chip, no stale chip
            Assert.Equal(("srcOffChip", "srcOffNote"), (off.GetProperty("chip").GetString(), off.GetProperty("tip").GetString()));
            Assert.Equal("<span class=\"na\">noData</span>", off.GetProperty("pct").GetString());
            Assert.All(off.GetProperty("tiles").EnumerateArray(), e => Assert.Contains("<span class=\"na\">noData</span>", e.GetString(), StringComparison.Ordinal));
            Assert.All(off.GetProperty("subs").EnumerateArray(), e => Assert.Equal("", e.GetString()));
            Assert.True(off.GetProperty("line").GetBoolean());
            Assert.False(off.GetProperty("setup").GetBoolean());   // switched off on purpose: no setup card
        }
        Assert.Equal(2, r.GetProperty("off").GetProperty("shows").GetInt32());   // the change repainted the readings at once
        var back = r.GetProperty("back");
        Assert.Equal(4, back.GetProperty("shows").GetInt32());
        Assert.Equal(["gridChip", "staleChip", "maxChip"], back.GetProperty("chips").EnumerateArray().Select(e => e.GetString()));
        Assert.False(back.GetProperty("line").GetBoolean());

        // the chip and the sentence in both languages; the sentence names the automatic eco and hibernate
        var (en, uk) = PageI18nTests.Dictionaries(page);
        Assert.True(en.Contains("srcOffChip") && uk.Contains("srcOffChip"));
        var notes = OffNote().Matches(page).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(2, notes.Count);
        Assert.Contains("eco", notes[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("hibernat", notes[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("еко", notes[1], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("гібернац", notes[1], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SrcPaintOff_EverySourceOff_RingKeepsItsTrackOnly()
    {
        // the charge arc (a zero-length round-capped arc still draws a dot), the faint red and amber zones and the level notches
        var r = PageSetupTests.Run("""
            answer('GET /api/health', health('off'));
            answer('GET /api/reading-sources', sources({ id: 'bluetooth', enabled: false, available: true, problem: null }));
            """, """
            (async () => {
              await srcReady;
              const MARKS = ['arc', 'zoneR', 'zoneA', 'ticks'], shown = () => MARKS.filter((id) => $(id).style.display !== 'none');
              lastNow = {}; show();
              const out = { off: shown() };
              answer('GET /api/health', health('on'));
              await srcLoad();
              out.back = shown();
              console.log(JSON.stringify(out));
            })();
            """);
        Assert.Empty(r.GetProperty("off").EnumerateArray());
        Assert.Equal(["arc", "zoneR", "zoneA", "ticks"], r.GetProperty("back").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void SrcPaintOff_EverySourceOff_TitleCarriesNoCharge()
    {
        var r = PageSetupTests.Run("""
            answer('GET /api/health', health('off'));
            answer('GET /api/reading-sources', sources({ id: 'bluetooth', enabled: false, available: true, problem: null }));
            """, """
            (async () => {
              await srcReady;
              lastNow = {};
              document.title = 'tabTitle{"soc":87}';   // what render left from the old reading
              show();
              console.log(JSON.stringify({ title: document.title }));
            })();
            """);
        Assert.Equal("srcOffChip", r.GetProperty("title").GetString());
    }
}
