using BluettiWatcher.Update;
using System.Text.Json;

namespace BluettiWatcher.Tests;

/// <summary>The schedule card's notes in plain words: an error's type, a settings key or a queue's code is only in what the icon copies. Run in Jint over the whole page script.</summary>
public sealed partial class PageI18nTests
{
    [Theory]
    [InlineData("dtek-config", "datasetUrl must be https", "datasetUrl must be https")]
    [InlineData("dtek-module-error", "IOException", "module error: IOException")]
    [InlineData("dtek-queues-unknown", "-", "the house's queues are not known: set dtekWatcher.queues (such as GPV1.1)")]
    public void Show_ScheduleNote_PlainWordsAndTheServiceTextOnlyCopied(string code, string arg, string text)
    {
        string test = NoRecentReading + CopyCapture + $$"""
            const note = $('dtekNote'), list = icons(note), out = [];
            lastNow.dtekWatcher = { state: 'none', windows: [], queues: [], queue: null, notes: [{ code: {{Js(code)}}, text: {{Js(text)}}, args: [{{Js(arg)}}] }], note: {{Js(text)}} };
            for (const l of ['en', 'uk']) { lang = l; show(); out.push(note.textContent); }
            if (list.length) list[0].onclick();
            console.log(JSON.stringify([out, copied]));
            """;
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), test)));
        foreach (string line in doc.RootElement[0].EnumerateArray().Select(e => e.GetString()!))
        {
            Assert.DoesNotMatch("IOException|datasetUrl|dtekWatcher|GPV|\\{\\d|module|модул", line);
            Assert.NotEqual("", line);
        }
        Assert.Equal(JsonSerializer.Serialize(new[] { text }), JsonSerializer.Serialize(doc.RootElement[1]));
    }

    /// <summary>Where the schedule's time came from asks for nothing, so the card leaves it out; a note beside it stays.</summary>
    [Fact]
    public void Show_UpdateTimeUnreadable_IsNoNoteAndHidesNoOther()
    {
        string test = NoRecentReading + """
            const quiet = { code: 'dtek-update-unreadable', text: 'unreadable', args: [] }, loud = { code: 'dtek-site-blocked', text: 'blocked', args: [] }, out = [];
            for (const notes of [[quiet], [quiet, loud]]) {
              lastNow.dtekWatcher = { state: 'none', windows: [], queues: [], queue: null, today: '', tomorrow: '', notes, note: notes.map((n) => n.text).join('; ') };
              show(); out.push($('dtekNote').textContent === (notes.length > 1 ? t('n_dtek_site_blocked') : ''));
            }
            console.log(JSON.stringify(out));
            """;
        Assert.Equal("[true,true]", RunScript(WholePage(Page(), test)));
    }

    /// <summary>Every code the update can send, a new one of UpdateCodes among them.</summary>
    public static TheoryData<string> UpdateProblems() =>
    [
        .. typeof(UpdateCodes).GetFields().Select(f => (string)f.GetRawConstantValue()!),
        UpdateInstaller.NoPwsh, UpdateInstaller.PolicyRefuses, UpdateInstaller.TaskRights, UpdateInstaller.OtherFolder,
        UpdateInstaller.Health, UpdateInstaller.InstallerFailed, UpdateInstaller.Interrupted, UpdateInstaller.Hung, UpdateInstaller.StepFailed,
        BrokerRefresh.Declined, BrokerRefresh.Refused, BrokerRefresh.Failed, BrokerRefresh.ByHand,
        "off", "no-offer",
    ];

    [Theory]
    [MemberData(nameof(UpdateProblems))]
    public void Dictionary_HasTheUpdateProblemInBothLanguages(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        string page = Page().Replace("\r\n", "\n", StringComparison.Ordinal);
        var (start, _, end) = Blocks(page);
        string key = "up_" + code.Replace('-', '_');
        Assert.Equal(2, DictEntry().Matches(page[start..end]).Count(m => string.Equals(m.Groups[1].Value, key, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("GPV")]
    [InlineData("PowerShell")]
    [InlineData("module error")]
    [InlineData("помилка модуля")]
    [InlineData("dataset")]
    [InlineData("набір даних")]
    [InlineData("config.json")]
    public void Dictionary_HoldsNoServiceInternal(string word)
    {
        string page = Page().Replace("\r\n", "\n", StringComparison.Ordinal);
        var (start, _, end) = Blocks(page);
        // These two may say PowerShell: the reader has to install it by that name, or to type a command into it
        Assert.Empty(DictEntry().Matches(page[start..end]).Where(m => m.Groups[2].Value.Contains(word, StringComparison.Ordinal)
            && (word, m.Groups[1].Value) is not ("PowerShell", "up_no_pwsh" or "up_policy_refuses")).Select(m => m.Groups[1].Value));
    }
}
