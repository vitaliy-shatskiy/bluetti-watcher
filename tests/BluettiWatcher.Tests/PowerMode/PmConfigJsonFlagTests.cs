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

    private const string ConfiguredPrefix = "BwCfgEco";

    /// <summary>An install's powerMode section with every name set: the flag, its mutex, its task prefix and an extra reader (Users stands in for the account).</summary>
    private static string AllNames(string mutex) =>
        $$"""{ "powerMode": { "flagPath": {flag}, "mutex": {{JsonSerializer.Serialize(mutex)}}, "taskPrefix": "{{ConfiguredPrefix}}", "extraReaders": ["Users"] } }""";

    /// <summary>The configured flag's folder as such an install leaves it: SYSTEM and Administrators Full, the user Modify, the extra reader Read.</summary>
    private static async Task GrantTheReaderAsync(Box box)
    {
        string folder = Path.GetDirectoryName(box.Configured)!;
        Directory.CreateDirectory(folder);
        Res r = await SpawnAsync("pwsh", ["-NoProfile", "-NonInteractive", "-Command", $"$ErrorActionPreference = 'Stop'; {AclPs}Set-TestAcl $env:FLAG_DIR 'Modify' @('S-1-5-32-545=ReadAndExecute')"], Merge(BaseEnv(), Env(("FLAG_DIR", folder))));
        Eq(0, r.Status, "building the folder: " + r.Out + r.Err);
    }

    /// <summary>A flag as the service writes it on mains: by the station, with its battery block.</summary>
    private const string ServiceNormal = """{ "mode": "normal", "since": "2026-12-21T18:04:20+02:00", "by": "station", "battery": { "soc": 80, "at": "2026-12-21T18:04:20+02:00", "level": "ok", "mains": true, "hibernateAt": 15 } }""" + "\n";

    [Fact]
    public async Task Status_FolderGrantsTheConfiguredReader_ReadsTheServicesFlag()
    {
        await using Cleanup t = new();
        Machine m = NewMachine(t, gpu: [300, 150, 340]);
        Box box = new(t, AllNames(UniqueMutex()));
        await GrantTheReaderAsync(box);
        WriteText(box.Configured, ServiceNormal);

        Res r = await CliAsync(["status"], null, box.Env(m));

        Eq(0, r.Status, r.Out + r.Err);
        Eq("power mode: normal", Lines(r.Out)[0], r.Out);
    }

    [Fact]
    public async Task Off_FolderGrantsTheConfiguredReader_Writes()
    {
        await using Cleanup t = new();
        Machine m = NewMachine(t);
        Box box = new(t, AllNames(UniqueMutex()));
        await GrantTheReaderAsync(box);
        WriteText(box.Configured, OldEmergency);

        Res r = await CliAsync(["off"], null, box.Env(m));

        Eq(0, r.Status, r.Out + r.Err);
        Match("^power mode: normal", r.Out);
        Match("\"mode\": \"normal\"", ReadText(box.Configured));
    }

    [Fact]
    public async Task Eco_ConfigJsonNamesEveryName_EndTaskCarriesThem()
    {
        await using Cleanup t = new();
        Machine m = NewMachine(t);
        string mutex = UniqueMutex();
        Box box = new(t, AllNames(mutex));
        await GrantTheReaderAsync(box);

        Res r = await CliAsync(["eco", "-For", "30"], null, box.Env(m));

        Eq(0, r.Status, r.Out + r.Err);
        string task = Path.Combine(m.Sim, $"task-{ConfiguredPrefix}End.xml");
        Ok(File.Exists(task), string.Join('\n', m.Calls()));
        Ok(Has(ReadUtf16(task), $"-FlagFile &quot;{box.Configured}&quot; -Mutex {mutex} -TaskPrefix {ConfiguredPrefix} -ExtraReaders &quot;Users&quot;"), ReadUtf16(task));
    }

    /// <summary>POWER_MODE_FILE names another install's flag: none of config.json's names is mixed into its own.</summary>
    [Fact]
    public async Task Eco_PowerModeFileSet_TakesNoNameFromConfigJson()
    {
        await using Cleanup t = new();
        Machine m = NewMachine(t);
        Box box = new(t, AllNames(UniqueMutex()));
        string fromEnv = Path.Combine(Path.GetDirectoryName(box.ProgramData)!, "env", "power-mode.json");

        Res r = await CliAsync(["eco", "-For", "30"], fromEnv, box.Env(m));

        Eq(0, r.Status, r.Out + r.Err);
        Ok(File.Exists(m.TaskFile) && !File.Exists(Path.Combine(m.Sim, $"task-{ConfiguredPrefix}End.xml")), string.Join('\n', m.Calls()));
    }

    [Fact]
    public async Task Eco_TaskPrefixInTheEnvironment_BeatsConfigJson()
    {
        await using Cleanup t = new();
        Machine m = NewMachine(t);
        Box box = new(t, AllNames(UniqueMutex()));
        await GrantTheReaderAsync(box);

        Res r = await CliAsync(["eco", "-For", "30"], null, Merge(box.Env(m), Env(("POWER_MODE_TASK_PREFIX", "BwEnvEco"))));

        Eq(0, r.Status, r.Out + r.Err);
        Ok(File.Exists(Path.Combine(m.Sim, "task-BwEnvEcoEnd.xml")) && !File.Exists(Path.Combine(m.Sim, $"task-{ConfiguredPrefix}End.xml")), string.Join('\n', m.Calls()));
    }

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
