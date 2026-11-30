using System.Text.Json;
using System.Text.RegularExpressions;
using BluettiWatcher.Modes;
using BluettiWatcher.Modes.Broker;
using BluettiWatcher.Modes.Modules;
using BluettiWatcher.Tests.Modes;

namespace BluettiWatcher.Tests;

/// <summary>The page's own copies of the service's limits say what the service checks: a changed limit turns these red.</summary>
public sealed partial class PageI18nTests
{
    [GeneratedRegex(@"\d+")]
    private static partial Regex Number();

    [GeneratedRegex("[a-z]{2,}")]
    private static partial Regex LatinWord();

    private static readonly ModuleRegistry NoModules = new([]);

    /// <summary>The longest text the check takes, searched from 1 up.</summary>
    private static int Longest(Func<string, bool> taken) => Enumerable.Range(1, 200).TakeWhile(n => taken(new string('x', n))).Last();

    private static int LongestName() =>
        Longest(name => ModesValidation.Mode(new Mode { Id = "x", Name = name }, NoModules).Count == 0);

    /// <summary>A dictionary text in both languages.</summary>
    private static string[] Texts(string key)
    {
        using var doc = JsonDocument.Parse(RunScript(WholePage(Page(), $"console.log(JSON.stringify([I18N.en.{key}, I18N.uk.{key}]));")));
        return [.. doc.RootElement.EnumerateArray().Select(e => e.GetString()!)];
    }

    [Fact]
    public void ErrId_SaysTheLengthAndTheIdsTheServiceKeeps()
    {
        foreach (string text in Texts("errId"))
        {
            Assert.Equal(["1", $"{Longest(ModesValidation.ValidId)}", "0", "9"], Number().Matches(text).Select(m => m.Value));   // from 1 to 32 characters a-z, 0-9
            string taken = text[(text.IndexOf(';', StringComparison.Ordinal) + 1)..];
            Assert.Equal(ModesValidation.ReservedIds.Order(StringComparer.Ordinal),
                LatinWord().Matches(taken).Select(m => m.Value).Except(["and", "are", "taken"], StringComparer.Ordinal).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void MpSayMode_NameAndActions_SayTheServicesLimits()
    {
        var r = RunPanel("""
            console.log(JSON.stringify([mpSayMode({ actions: [] }, 'name').say, mpSayMode({ actions: [] }, 'actions').say, mpSayRule('rules').say]));
            """);
        Assert.Equal([$$"""errLen{"a":1,"b":{{LongestName()}}}""", $$"""errItems{"n":{{ModesValidation.MaxActions}}}""", $$"""errItems{"n":{{ModesValidation.MaxRules}}}"""],
            r.EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void ModeEditor_IdAndName_TakeAsMuchAsTheService()
    {
        var r = RunPanel("""
            mpNewMode();
            const max = (k) => walk($('modesEdit'), (x) => x.tagName === 'INPUT' && x.attrs['data-f'] === k).map((x) => x.maxLength);
            console.log(JSON.stringify({ id: max('id'), name: max('name'), slug: mpSlug('A long name '.repeat(20)) }));
            """);
        Assert.Equal([Longest(ModesValidation.ValidId)], r.GetProperty("id").EnumerateArray().Select(e => e.GetInt32()));
        Assert.Equal([LongestName()], r.GetProperty("name").EnumerateArray().Select(e => e.GetInt32()));
        Assert.True(ModesValidation.ValidId(r.GetProperty("slug").GetString()));
    }

    [Fact]
    public void MpSaveMode_RefusedAtTheMostModes_SaysTheServicesNumber()
    {
        var r = RunPanel($$"""
            (async () => {
              const out = [];
              for (const n of [{{ModesValidation.MaxModes}} - 1, {{ModesValidation.MaxModes}}]) {
                mpView.settings.modes = Array.from({ length: n }, (_, i) => ({ id: `m${i}`, name: `m${i}`, flagWord: 'normal', builtIn: false, actions: [] }));
                mpNewMode(); mpDraft.mode.id = 'other';
                answers = [{ status: 409, body: 'no' }];
                await mpSaveMode();
                out.push(mpDraft.msg);
              }
              console.log(JSON.stringify(out));
            })();
            """);
        Assert.Equal(["modesNotSaved", $$"""errModes{"n":{{ModesValidation.MaxModes}}}"""], r.EnumerateArray().Select(e => e.GetString()));
    }

    /// <summary>The numbers in an action type's sentence are its schema's bounds, each range once, in the schema's order.</summary>
    [Fact]
    public void ActionSentences_Numbers_AreTheSchemasBounds()
    {
        IActionModule[] modules = [new CpuPolicyModule(new FakePowerSchemes()), new DisplayOffTimeoutModule(new FakePowerSchemes()),
            new GpuPowerLimitModule(new FakeNvidiaSmi(), new FakeAdminBroker((_, _) => new BrokerResult(true, null, null)))];
        foreach (var d in modules.Select(m => m.Descriptor))
        {
            var bounds = d.SettingsSchema["properties"]!.AsObject().Select(p => p.Value!).Where(p => p["minimum"] is not null)
                .Select(p => $"{p["minimum"]} {p["maximum"]}").Distinct(StringComparer.Ordinal).ToList();
            Assert.NotEmpty(bounds);
            foreach (string text in Texts("eh_" + d.TypeId.Replace('.', '_')))
                Assert.Equal(string.Join(' ', bounds), string.Join(' ', Number().Matches(text).Select(m => m.Value)));
        }
    }
}
