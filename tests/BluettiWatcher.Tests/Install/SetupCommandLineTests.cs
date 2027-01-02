using BluettiWatcher.Install;

namespace BluettiWatcher.Tests.Install;

/// <summary>The setup commands on the command line: their options, what they refuse, and which one runs.</summary>
public sealed class SetupCommandLineTests
{
    [Fact]
    public void Install_takes_its_options()
    {
        Assert.Equal(new InstallOptions(InstallMode.Attended, Port: null, DryRun: false, AllowDowngrade: false), Install());
        Assert.Equal(new InstallOptions(InstallMode.Unattended, 18941), Install("--unattended", "--port", "18941"));
        Assert.Equal(new InstallOptions(InstallMode.Repair, 65535), Install("--port", "65535", "--repair"));
        Assert.Equal(new InstallOptions(DryRun: true, AllowDowngrade: true), Install("--dry-run", "--allow-downgrade"));
    }

    private static InstallOptions? Install(params string[] options)
    {
        var request = Cli.Parse(["--install", .. options]);
        Assert.Equal((CliAction.Install, ""), (request.Action, request.Message));
        return request.Install;
    }

    [Fact]
    public void Uninstall_deletes_the_data_only_when_asked()
    {
        Assert.Equal(new CliRequest(CliAction.Uninstall, Uninstall: new UninstallOptions(DeleteData: false)), Cli.Parse(["--uninstall"]));
        Assert.Equal(new CliRequest(CliAction.Uninstall, Uninstall: new UninstallOptions(DeleteData: true)), Cli.Parse(["--uninstall", "--delete-data"]));
        Assert.Equal(new CliRequest(CliAction.Uninstall, Uninstall: new UninstallOptions(WakeOnly: true)), Cli.Parse(["--uninstall", "--wake-only"]));
    }

    [Theory]
    [InlineData("--unattended and --repair exclude each other", "--install", "--unattended", "--repair")]
    [InlineData("--port must be a number from 1 to 65535 (it is '0')", "--install", "--port", "0")]
    [InlineData("--port must be a number from 1 to 65535 (it is '65536')", "--install", "--port", "65536")]
    [InlineData("--port must be a number from 1 to 65535 (it is 'x')", "--install", "--port", "x")]
    [InlineData("--port needs a value", "--install", "--port")]
    [InlineData("unknown flag '--delete-data'", "--install", "--delete-data")]
    [InlineData("unknown flag '--data-dir'", "--install", "--data-dir", "x")]
    [InlineData("--delete-data and --wake-only exclude each other", "--uninstall", "--wake-only", "--delete-data")]
    [InlineData("unknown flag '--dry-run'", "--uninstall", "--dry-run")]
    [InlineData("unknown argument 'all'", "--uninstall", "all")]
    [InlineData("unknown flag '--update-register'", "--update-register", "--port", "18941")]
    [InlineData("unknown flag '--update-run'", "--update-run", "x")]
    // not the first word: a line of the service never installs
    [InlineData("unknown flag '--install'", "--dry-run", "--install")]
    [InlineData("unknown flag '--uninstall'", "--port", "18941", "--uninstall")]
    public void A_wrong_setup_line_is_refused(string message, params string[] args) =>
        Assert.Equal(new CliRequest(CliAction.Error, message), Cli.Parse(args));

    [Fact]
    public void Help_wins_over_a_setup_command() =>
        Assert.Equal(CliAction.Help, Cli.Parse(["--install", "--help"]).Action);

    [Theory]
    [InlineData("--install", 5)]
    [InlineData("--uninstall", 1)]
    [InlineData("--update-register", 3)]
    [InlineData("--update-run", 4)]
    public async Task Each_command_runs_its_own_body_and_gives_its_exit_code(string command, int exit)
    {
        var setup = new SetupCommands((_, _, _) => Task.FromResult(5), (_, _, _) => Task.FromResult(1), (_, _) => Task.FromResult(3), (_, _) => Task.FromResult(4));
        var outcome = await Cli.ExecuteAsync([command], TextWriter.Null, TextWriter.Null, setup, _ => throw new InvalidOperationException("no login"));
        Assert.Equal(new CliOutcome(exit, null), outcome);
    }

    [Fact]
    public void Help_names_the_two_commands_of_a_user_with_their_options_and_not_those_of_an_update()
    {
        foreach (string word in new[] { "--install", "--uninstall", "--dry-run", "--port", "--allow-downgrade", "--unattended", "--repair", "--delete-data", "--wake-only" })
            Assert.Contains(word, Cli.Usage, StringComparison.Ordinal);
        Assert.DoesNotContain("--update-", Cli.Usage, StringComparison.Ordinal);
    }

    /// <summary>The wizard shows its own sentence for each code; one it does not know becomes "an unexpected error".</summary>
    [Fact]
    public void Each_code_of_a_failure_has_its_sentence_in_both_languages_of_the_wizard()
    {
        string script = File.ReadAllText(Path.Combine(HookPowerModeTests.FindRepo(), "installer", "setup.iss"));
        string known = Assert.Single(script.Split('\n'), l => l.Contains("Reasons = '", StringComparison.Ordinal)).Split('\'')[1];
        string[] codes = [.. typeof(InstallProblem).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!)];   // string constants
        Assert.Contains(InstallProblem.BusyCode, codes);
        Assert.Equal(codes.Where(c => c != InstallProblem.FailedCode).Order(StringComparer.Ordinal), known.Trim('|').Split('|').Order(StringComparer.Ordinal));
        foreach (string code in known.Trim('|').Split('|').Append("unknown"))
        {
            foreach (string language in new[] { "en", "uk" })
                Assert.Contains($"\n{language}.Reason_{code.Replace('-', '_')}=", script, StringComparison.Ordinal);
        }
    }
}
