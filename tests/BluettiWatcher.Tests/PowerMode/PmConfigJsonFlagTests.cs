// The command line's flag when POWER_MODE_FILE is not set: the one the installed service reads from config.json
// (%LOCALAPPDATA%\bluetti-watcher\config.json), else %ProgramData%\BluettiWatcher\power-mode.json. Both folders are the
// test's own, so neither the machine's config nor its flag is ever read.
using System.Text.Json;
using static BluettiWatcher.Tests.PowerModeScript.Pm;

namespace BluettiWatcher.Tests.PowerModeScript;

public sealed class PmConfigJsonFlagTests
{
    /// <summary>A %LOCALAPPDATA% and a %ProgramData% of the test's own; <see cref="Configured"/> is the flag config.json names.</summary>
    private sealed class Box
    {
        public Box(Cleanup t, string? config)
        {
            string dir = MkTemp(t, "power-mode-cfgflag-");
            // The default flag's folder gets the flag's own ACL: reset before the tree is removed.
            t.After(() => Icacls(dir, "/reset", "/T", "/Q"));
            LocalAppData = Path.Combine(dir, "lad");
            ProgramData = Path.Combine(dir, "pd");
            Configured = Path.Combine(dir, "service", "power-mode.json");
            Default = Path.Combine(ProgramData, "BluettiWatcher", "power-mode.json");
            Directory.CreateDirectory(Path.Combine(LocalAppData, "bluetti-watcher"));
            Directory.CreateDirectory(ProgramData);
            if (config is not null)
                File.WriteAllText(Path.Combine(LocalAppData, "bluetti-watcher", "config.json"), config.Replace("{flag}", JsonSerializer.Serialize(Configured), StringComparison.Ordinal));
        }

        public string LocalAppData { get; }
        public string ProgramData { get; }
        public string Configured { get; }
        public string Default { get; }

        public Dictionary<string, string> Env(Machine m) => Merge(m.Env, new() { ["LOCALAPPDATA"] = LocalAppData, ["ProgramData"] = ProgramData });
    }

    private const string NamesTheFlag = """{ "powerMode": { "flagPath": {flag} } }""";

    [Fact]
    public async Task On_ConfigJsonNamesTheFlag_WritesThatFlagOnly()
    {
        await using Cleanup t = new();
        Machine m = NewMachine(t);
        Box box = new(t, NamesTheFlag);

        Res r = await CliAsync(["on"], null, box.Env(m));

        Eq(0, r.Status, r.Out + r.Err);
        Ok(File.Exists(box.Configured), r.Out);
        Ok(!File.Exists(box.Default), "a second flag beside the service's");
    }

    [Fact]
    public async Task On_TopLevelFlagPathInConfigJson_WritesThatFlag()
    {
        await using Cleanup t = new();
        Machine m = NewMachine(t);
        Box box = new(t, """{ "flagPath": {flag} }""");

        Res r = await CliAsync(["on"], null, box.Env(m));

        Eq(0, r.Status, r.Out + r.Err);
        Ok(File.Exists(box.Configured) && !File.Exists(box.Default), r.Out);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{ not json")]
    [InlineData("""{ "pollSec": 0 }""")]
    [InlineData("""{ "powerMode": { "flagPath": "service\\power-mode.json" } }""")]
    public async Task On_NoUsableFlagInConfigJson_WritesTheDefaultFlag(string? config)
    {
        await using Cleanup t = new();
        Machine m = NewMachine(t);
        Box box = new(t, config);

        Res r = await CliAsync(["on"], null, box.Env(m));

        Eq(0, r.Status, r.Out + r.Err);
        Ok(File.Exists(box.Default), r.Out);
    }

    [Fact]
    public async Task On_PowerModeFileSet_BeatsConfigJson()
    {
        await using Cleanup t = new();
        Machine m = NewMachine(t);
        Box box = new(t, NamesTheFlag);
        string fromEnv = Path.Combine(Path.GetDirectoryName(box.ProgramData)!, "env", "power-mode.json");

        Res r = await CliAsync(["on"], fromEnv, box.Env(m));

        Eq(0, r.Status, r.Out + r.Err);
        Ok(File.Exists(fromEnv), r.Out);
        Ok(!File.Exists(box.Configured) && !File.Exists(box.Default), "the configured or the default flag written");
    }

    [Fact]
    public async Task Eco_ConfigJsonNamesTheFlag_EndTaskNamesItToo()
    {
        await using Cleanup t = new();
        Machine m = NewMachine(t);
        Box box = new(t, NamesTheFlag);

        Res r = await CliAsync(["eco", "-For", "30"], null, box.Env(m));

        Eq(0, r.Status, r.Out + r.Err);
        Ok(File.Exists(box.Configured), r.Out);
        string? xml = m.TaskXml();
        Ok(xml is not null && Has(xml, $"-Path &quot;{box.Configured}&quot; -FlagFile &quot;{box.Configured}&quot;"), xml ?? "no end task");
    }
}
