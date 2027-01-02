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
    }

    [Theory]
    [InlineData("--unattended and --repair exclude each other", "--install", "--unattended", "--repair")]
    [InlineData("--port must be a number from 1 to 65535 (it is '0')", "--install", "--port", "0")]
    [InlineData("--port must be a number from 1 to 65535 (it is '65536')", "--install", "--port", "65536")]
    [InlineData("--port must be a number from 1 to 65535 (it is 'x')", "--install", "--port", "x")]
    [InlineData("--port needs a value", "--install", "--port")]
    [InlineData("unknown flag '--delete-data'", "--install", "--delete-data")]
    [InlineData("unknown flag '--data-dir'", "--install", "--data-dir", "x")]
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
    public async Task A_command_without_a_body_says_so_and_exits_2()
    {
        using var error = new StringWriter();
        Assert.Equal(2, await SetupCommands.NotImplementedAsync("--install", error));
        Assert.Equal("Bluetti Watcher: COULD NOT RUN: --install is not implemented" + Environment.NewLine, error.ToString());
    }
}
