using System.Text;
using BluettiWatcher.Http;
using BluettiWatcher.Install;
using BluettiWatcher.Io;
using BluettiWatcher.Modes;
using BluettiWatcher.PowerMode;
using BluettiWatcher.Tests.Modes;

namespace BluettiWatcher.Tests.Install;

/// <summary>How an uninstall puts back what a power mode changed, against a scripted service and power-mode command.</summary>
public sealed class UninstallModesTests
{
    private const string Normal = """{"pending":false,"activeModeId":"normal"}""";
    private const string Changing = """{"pending":true,"activeModeId":"eco"}""";

    private readonly List<string> _asked = [];

    private async Task<string?> ToNormalAsync(Func<int, ServiceAnswer> answer)
    {
        var modes = new UninstallModes((port, path, json) => { _asked.Add($"{port} {path} {json}"); return answer(_asked.Count); }, new Command(new(0, [], false)), (_, _) => Task.CompletedTask);
        return await modes.ServiceToNormalAsync(18999, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task The_service_is_asked_for_normal_and_waited_for()
    {
        Assert.Null(await ToNormalAsync(n => n < 3 ? new(202, Changing) : new(200, Normal)));
        Assert.Equal(["""18999 api/modes/select {"mode":"normal"}""", "18999 api/modes ", "18999 api/modes "], _asked);
    }

    [Theory]
    [InlineData(ServiceAnswer.NoService, "refused", "it does not listen")]
    [InlineData(ServiceAnswer.NoAnswer, "timed out", "it did not answer")]
    [InlineData(409, "the legacy engine", "it answered 409")]
    [InlineData(200, "<html>", "another program answers on its port")]
    [InlineData(200, "{}", "another program answers on its port")]
    [InlineData(200, """{"pending":false,"activeModeId":"eco"}""", "the mode eco is on")]
    public async Task Any_other_answer_is_not_normal(int status, string body, string why) =>
        Assert.Equal(why, await ToNormalAsync(_ => new(status, body)));

    [Fact]
    public async Task A_change_that_never_ends_is_waited_for_a_minute_at_most()
    {
        Assert.Equal("the change did not end within a minute", await ToNormalAsync(_ => new(202, Changing)));
        Assert.Equal(1 + UninstallModes.Looks, _asked.Count);
    }

    [Theory]
    [InlineData(0, "power mode: normal", false, null)]
    [InlineData(0, "warn: the Balanced plan could not be set (x): it stays owed in the flag, run off again", false, "warn: the Balanced plan could not be set (x): it stays owed in the flag, run off again")]
    [InlineData(2, "power mode: COULD NOT RUN: busy", false, "power mode: COULD NOT RUN: busy")]
    [InlineData(-1, "", true, "power-mode off gave no answer in 60 s")]
    public async Task The_command_is_done_only_when_nothing_is_owed(int exit, string line, bool timedOut, string? why)
    {
        var command = new Command(new(exit, [line], timedOut));
        var config = new StationConfig { FlagPath = @"C:\flags\power-mode.json" };
        var modes = new UninstallModes((_, _, _) => throw new InvalidOperationException("no service"), command, (_, _) => Task.CompletedTask);
        Assert.Equal(why, await modes.OffAsync(config, TestContext.Current.CancellationToken));
        Assert.Equal(["off", "-Source", "station", "-Path", @"C:\flags\power-mode.json"], command.Args);

        // a service that only logged what it would do has changed nothing
        command.Args = null;
        config.DryRun = true;
        Assert.Null(await modes.OffAsync(config, TestContext.Current.CancellationToken));
        Assert.Null(command.Args);
    }

    [Theory]
    [InlineData("eco", "applied", "", true)]
    [InlineData("eco", "prepared", "", true)]
    [InlineData("eco", "restore-failed", "", true)]
    [InlineData("eco", "restore-failed", ",\"final\":true", false)]
    [InlineData("eco", "restored", "", false)]
    [InlineData("eco", "relinquished", "", false)]
    [InlineData("normal", "applied", "", false)]
    public void Only_what_another_mode_still_holds_counts_as_changed(string mode, string last, string more, bool changed)
    {
        string dir = Directory.CreateTempSubdirectory("bluetti-uninstall-test-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "modes-journal.jsonl"),
                """{"seq":1,"kind":"applied","modeId":"eco","typeId":"t","key":"k"}""" + "\n"
                + $$"""{"seq":2,"kind":"{{last}}","modeId":"{{mode}}","typeId":"t","key":"k"{{more}}}""" + "\n");
            Assert.Equal(changed ? ["t"] : [], UninstallModes.StillChanged(dir));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task The_services_own_api_takes_the_question_and_its_answer_is_read_as_normal()
    {
        string dir = Directory.CreateTempSubdirectory("bluetti-uninstall-test-").FullName;
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var config = new StationConfig { DataDir = dir, FlagPath = Path.Combine(dir, "flag", "power-mode.json") };
            var clock = new ManualClock(new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero));
            using var engine = new ModesEngine(config, new ModuleRegistry([new FakeModule(BuiltInModes.PowerPlanType, new FakeMachine())]), new ModesStore(dir),
                new ModeJournal(Path.Combine(dir, ModeJournal.FileName)), new FakeFlagWriter(), clock, _ => { });
            engine.Start(clock.Now.AddDays(-1));
            await engine.SelectAsync(BuiltInModes.Eco, ct);
            Assert.Equal([BuiltInModes.PowerPlanType], UninstallModes.StillChanged(dir));   // the positive control

            (string Path, string? Json) question = default;
            var asking = new UninstallModes((_, path, json) => { question = (path, json); return new(ServiceAnswer.NoService, ""); }, new Command(new(0, [], false)), (_, _) => Task.CompletedTask);
            await asking.ServiceToNormalAsync(config.Port, ct);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["host"] = $"127.0.0.1:{config.Port}", ["x-station"] = "1" };
            var answer = await new ModesApi(config, engine).HandleAsync(new HttpRequest("POST", "/" + question.Path, new Dictionary<string, string>(StringComparer.Ordinal), headers, Encoding.UTF8.GetBytes(question.Json ?? "")), ct);

            Assert.Null(await ToNormalAsync(_ => new(answer.Status, Encoding.UTF8.GetString(answer.Body))));
            Assert.Empty(UninstallModes.StillChanged(dir));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>The seam: the arguments and the environment the real command takes. Its flag owes no plan, so nothing but the flag is touched.</summary>
    [Fact]
    [Trait("Category", "Integration")]
    public async Task The_real_command_ends_an_emergency_in_the_flag_and_makes_no_flag_where_there_is_none()
    {
        string dir = Directory.CreateTempSubdirectory("bluetti-uninstall-test-").FullName;
        try
        {
            var ct = TestContext.Current.CancellationToken;
            string flag = Path.Combine(dir, "flag", "power-mode.json");
            var config = new StationConfig { PowerMode = new PowerModeConfig { FlagPath = flag, Mutex = $@"Local\BluettiWatcherTest-{Guid.NewGuid():N}", TaskPrefix = "BluettiWatcherTest" } };
            var modes = new UninstallModes((_, _, _) => throw new InvalidOperationException("no service"), new InProcessPowerMode(), (_, _) => Task.CompletedTask);
            Assert.Null(await modes.OffAsync(config, ct));
            Assert.False(File.Exists(flag));

            // written by the command itself: a folder made by another program is not trusted
            await new InProcessPowerMode().RunAsync([.. PowerModeAdapter.EmergencyArgs, "-Path", flag], TimeSpan.FromMinutes(1), ct, config.PowerModeEnvironment);
            Assert.Equal("emergency", await ModeAsync());
            Assert.Null(await modes.OffAsync(config, ct));
            Assert.Equal("normal", await ModeAsync());

            async Task<string?> ModeAsync() => FlagFileReader.Parse(await File.ReadAllTextAsync(flag, ct), DateTimeOffset.UnixEpoch)?.Mode;
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private sealed class Command(ProcessResult answer) : IPowerModeRunner
    {
        public IReadOnlyList<string>? Args { get; set; }

        public Task<ProcessResult> RunAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct, IReadOnlyDictionary<string, string>? env = null)
        {
            Args = args;
            return Task.FromResult(answer);
        }
    }
}
