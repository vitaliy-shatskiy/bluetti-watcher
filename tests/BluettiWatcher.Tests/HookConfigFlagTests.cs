// The hook's flag as the exe finds it (BluettiWatcher.exe hook): POWER_MODE_FILE, else the flag config.json names, else
// the default one. %LOCALAPPDATA%, %ProgramData% and TEMP are the test's own: the machine's config, flag and session
// records are never read. A real process: the hook takes these folders from its environment.
using System.Text.Json;
using BluettiWatcher.Tests.PowerModeScript;

namespace BluettiWatcher.Tests;

[Trait("Category", "Integration")]
public sealed class HookConfigFlagTests : IDisposable
{
    private const string ConfiguredSince = "2026-10-03T01:20:00+03:00";
    private const string ConfiguredHead = "power mode: EMERGENCY since 03.10.2026 01:20";
    private const string DefaultSince = "2026-10-04T02:30:00+03:00";
    private const string DefaultHead = "power mode: EMERGENCY since 04.10.2026 02:30";
    private const string EnvSince = "2026-10-05T03:40:00+03:00";
    private const string EnvHead = "power mode: EMERGENCY since 05.10.2026 03:40";

    private readonly string _dir = Directory.CreateTempSubdirectory("power-mode-hookcfg-").FullName;

    /// <summary>Three flags that differ in their since, so the header tells which one was read.</summary>
    public HookConfigFlagTests()
    {
        Directory.CreateDirectory(Path.Join(_dir, "temp"));
        WriteFlag(Configured, ConfiguredSince);
        WriteFlag(Path.Join(_dir, "pd", "BluettiWatcher", "power-mode.json"), DefaultSince);
        WriteFlag(FromEnvironment, EnvSince);
    }

    private string Configured => Path.Join(_dir, "service", "power-mode.json");

    private string FromEnvironment => Path.Join(_dir, "env", "power-mode.json");

    private string NamesTheFlag => $$"""{ "powerMode": { "flagPath": {{JsonSerializer.Serialize(Configured)}} } }""";

    [Fact]
    public async Task SessionStart_ConfigJsonNamesTheFlag_ReadsThatFlag()
    {
        Assert.Equal(ConfiguredHead, await HeadAsync(NamesTheFlag));
    }

    [Fact]
    public async Task SessionStart_PowerModeFileSet_BeatsConfigJson()
    {
        Assert.Equal(EnvHead, await HeadAsync(NamesTheFlag, FromEnvironment));
    }

    /// <summary>An empty variable is none, as it is for the command line.</summary>
    [Fact]
    public async Task SessionStart_PowerModeFileEmpty_ReadsTheFlagConfigJsonNames()
    {
        Assert.Equal(ConfiguredHead, await HeadAsync(NamesTheFlag, ""));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{ not json")]
    [InlineData("""{ "pollSec": 0 }""")]
    [InlineData("""{ "powerMode": null }""")]
    [InlineData("""{ "powerMode": { "flagPath": "service\\power-mode.json" } }""")]
    [InlineData("""{ "powerMode": { "flagPath": "C:\\service\u0000\\power-mode.json" } }""")]
    public async Task SessionStart_NoUsableFlagInConfigJson_ReadsTheDefaultFlag(string? config)
    {
        Assert.Equal(DefaultHead, await HeadAsync(config));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static void WriteFlag(string file, string since)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, Pm.EmergencyJson(since));
    }

    /// <summary>The header the hook answers a SessionStart with, given this config.json (null = none) and POWER_MODE_FILE (null = not set).</summary>
    private async Task<string?> HeadAsync(string? config, string? powerModeFile = null)
    {
        string data = Path.Join(_dir, "lad", "bluetti-watcher");
        Directory.CreateDirectory(data);
        if (config is not null) await File.WriteAllTextAsync(Path.Join(data, "config.json"), config, TestContext.Current.CancellationToken);
        var env = Pm.Merge(Pm.BaseEnv(), Pm.Env(("LOCALAPPDATA", Path.Join(_dir, "lad")), ("ProgramData", Path.Join(_dir, "pd")), ("TEMP", Path.Join(_dir, "temp")), ("POWER_MODE_TZ", Pm.PinTz)));
        if (powerModeFile is not null) env["POWER_MODE_FILE"] = powerModeFile;

        using var hook = Pm.StartProc(Pm.Exe, ["hook"], env);
        var error = hook.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await hook.StandardInput.WriteAsync("""{ "hook_event_name": "SessionStart", "session_id": "s1" }""");
        hook.StandardInput.Close();
        string output = await hook.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await hook.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.True(hook.ExitCode == 0 && output.Length > 0, $"exit {hook.ExitCode}, stdout '{output}', stderr '{await error}'");
        using var answer = JsonDocument.Parse(output);
        return answer.RootElement.GetProperty("systemMessage").GetString();
    }
}
