using System.Reflection;
using System.Text.RegularExpressions;

namespace BluettiWatcher.Tests;

/// <summary>CONTRIBUTING.md "Adding a reading source": every type, member and file it names exists (design.md §4 Reading sources).</summary>
public sealed partial class ContributingDocTests
{
    [GeneratedRegex(@"`([^`]+)`")]
    private static partial Regex CodeSpan();

    [GeneratedRegex(@"^[A-Z]\w*(\.[A-Z]\w*)?$")]
    private static partial Regex TypeOrMember();

    private static string Section()
    {
        string text = File.ReadAllText(Path.Join(HookPowerModeTests.FindRepo(), "CONTRIBUTING.md")).Replace("\r\n", "\n", StringComparison.Ordinal);
        int start = text.IndexOf("\n## Adding a reading source\n", StringComparison.Ordinal);
        Assert.True(start >= 0, "CONTRIBUTING.md has no section \"Adding a reading source\"");
        int end = text.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        return text[start..(end < 0 ? text.Length : end)];
    }

    [Fact]
    public void The_source_section_names_types_that_exist()
    {
        string section = Section();
        var types = typeof(StationConfig).Assembly.GetTypes().Concat(typeof(ContributingDocTests).Assembly.GetTypes())
            .GroupBy(t => t.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var named = CodeSpan().Matches(section).Select(m => m.Groups[1].Value).ToList();
        int checkedNames = 0;
        foreach (string name in named)
        {
            if (name.Contains('/', StringComparison.Ordinal) && !name.Contains(' ', StringComparison.Ordinal))
            {
                Assert.True(File.Exists(Path.Join(HookPowerModeTests.FindRepo(), name)), $"CONTRIBUTING.md names {name}, which does not exist");
                continue;
            }
            if (!TypeOrMember().IsMatch(name)) continue;
            string[] parts = name.Split('.');
            Assert.True(types.TryGetValue(parts[0], out var type), $"CONTRIBUTING.md names the type {parts[0]}, which does not exist");
            if (parts.Length == 2)
                Assert.NotEmpty(type!.GetMember(parts[1], BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance));
            checkedNames++;
        }
        // The module type, the one list, the fallback and the tests to copy are all named.
        Assert.Subset(named.ToHashSet(StringComparer.Ordinal), new HashSet<string>(["SourceModule", "SourceModule.List", "FallbackReader", "IStationReader",
            nameof(SourceModulesTests), nameof(SourceSwitchApiTests), nameof(NoStationModeTests)], StringComparer.Ordinal));
        Assert.True(checkedNames >= 7);
    }
}
