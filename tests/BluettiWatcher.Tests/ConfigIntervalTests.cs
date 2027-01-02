namespace BluettiWatcher.Tests;

/// <summary>
/// config.json's poll intervals against maxGapSec: a gap over maxGapSec starts the decision over, so an interval that
/// leaves no room for a missed reading would never let a cut begin (BW-6). An interval under a second is refused at
/// load; a maxGapSec too short is raised to fit and named, so the service still runs and protects.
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
    [InlineData("""{"pollSec":0}""", "pollSec")]
    [InlineData("""{"fastPollSec":-5}""", "fastPollSec")]
    public void Load_IntervalUnderASecond_IsRefusedNamingTheKey(string json, string key)
    {
        var e = Assert.Throws<ArgumentException>(() => Load(json));
        Assert.Contains(key, e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"pollSec":600}""", 1800)]
    [InlineData("""{"pollSec":300}""", 900)]
    [InlineData("""{"fastPollSec":400}""", 1200)]
    [InlineData("""{"pollSec":600,"maxGapSec":1799}""", 1800)]
    public void Load_MaxGapTooShortForTheInterval_IsRaisedAndNamedOnHealth(string json, int gap)
    {
        var cfg = Load(json);
        Assert.Equal(gap, cfg.MaxGapSec);
        Assert.Contains("maxGapSec", cfg.IntervalProblem, StringComparison.Ordinal);
        Assert.Contains("maxGapSec", cfg.ConfigProblem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"pollSec":200}""")]
    [InlineData("""{"pollSec":600,"maxGapSec":1800}""")]
    public void Load_IntervalWithRoomForAMiss_LoadsUnchanged(string json)
    {
        var cfg = Load(json);
        Assert.Null(cfg.IntervalProblem);
        Assert.True(cfg.MaxGapSec >= StationConfig.GapIntervals * Math.Max(cfg.PollSec, cfg.FastPollSec));
    }

    [Fact]
    public void Load_TheFullerFileOfConfigurationMd_Loads()
    {
        string text = File.ReadAllText(Path.Join(HookPowerModeTests.FindRepo(), "docs", "configuration.md")).Replace("\r\n", "\n", StringComparison.Ordinal);
        int fuller = text.IndexOf("A fuller file.", StringComparison.Ordinal);
        Assert.True(fuller >= 0, "configuration.md has no \"A fuller file.\" example");
        int start = text.IndexOf("```json\n", fuller, StringComparison.Ordinal) + "```json\n".Length;
        int end = text.IndexOf("\n```", start, StringComparison.Ordinal);
        var cfg = Load(text[start..end]);
        Assert.Equal(60, cfg.PollSec);
        Assert.Null(cfg.IntervalProblem);
    }

    [Fact]
    public async Task ExecuteAsync_RefusedInterval_CouldNotRunExit2()
    {
        string file = Path.Combine(_dir, "config.json");
        await File.WriteAllTextAsync(file, """{"pollSec":0}""", TestContext.Current.CancellationToken);
        using var err = new StringWriter();
        var outcome = await Cli.ExecuteAsync(["--config", file, "--data-dir", _dir], TextWriter.Null, err, Install.NoSetup.Commands, _ => Task.FromResult(0));
        Assert.Equal(2, outcome.Exit);
        Assert.Contains("COULD NOT RUN", err.ToString(), StringComparison.Ordinal);
    }
}
