namespace BluettiWatcher.Tests;

/// <summary>
/// config.json's poll intervals against maxGapSec: a gap over maxGapSec starts the decision over, so an interval that
/// leaves no room for a missed reading would never let a cut begin (BW-6). Refused at load, as a bad flag is.
/// </summary>
public sealed class ConfigIntervalTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bluetti-interval-test-" + Guid.NewGuid().ToString("N"));

    public ConfigIntervalTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private StationConfig Load(string json)
    {
        string file = Path.Combine(_dir, "config.json");
        File.WriteAllText(file, json);
        return StationConfig.Load(["--config", file, "--data-dir", _dir]);
    }

    [Theory]
    [InlineData("""{"pollSec":600}""", "maxGapSec")]
    [InlineData("""{"pollSec":300}""", "maxGapSec")]
    [InlineData("""{"fastPollSec":400}""", "maxGapSec")]
    [InlineData("""{"pollSec":600,"maxGapSec":1799}""", "maxGapSec")]
    [InlineData("""{"pollSec":0}""", "pollSec")]
    [InlineData("""{"fastPollSec":-5}""", "fastPollSec")]
    public void Load_IntervalLeavingNoRoomForAMiss_IsRefusedNamingTheKey(string json, string key)
    {
        var e = Assert.Throws<ArgumentException>(() => Load(json));
        Assert.Contains(key, e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"pollSec":200}""")]
    [InlineData("""{"pollSec":600,"maxGapSec":1800}""")]
    public void Load_IntervalWithRoomForAMiss_Loads(string json) => Assert.NotNull(Load(json));

    [Fact]
    public void Load_TheFullerFileOfConfigurationMd_Loads()
    {
        string text = File.ReadAllText(Path.Join(HookPowerModeTests.FindRepo(), "docs", "configuration.md")).Replace("\r\n", "\n", StringComparison.Ordinal);
        int fuller = text.IndexOf("A fuller file.", StringComparison.Ordinal);
        Assert.True(fuller >= 0, "configuration.md has no \"A fuller file.\" example");
        int start = text.IndexOf("```json\n", fuller, StringComparison.Ordinal) + "```json\n".Length;
        int end = text.IndexOf("\n```", start, StringComparison.Ordinal);
        Assert.Equal(60, Load(text[start..end]).PollSec);
    }

    [Fact]
    public async Task ExecuteAsync_RefusedInterval_CouldNotRunExit2()
    {
        string file = Path.Combine(_dir, "config.json");
        await File.WriteAllTextAsync(file, """{"pollSec":600}""", TestContext.Current.CancellationToken);
        using var err = new StringWriter();
        var outcome = await Cli.ExecuteAsync(["--config", file, "--data-dir", _dir], TextWriter.Null, err, _ => Task.FromResult(0));
        Assert.Equal(2, outcome.Exit);
        Assert.Contains("COULD NOT RUN", err.ToString(), StringComparison.Ordinal);
    }
}
