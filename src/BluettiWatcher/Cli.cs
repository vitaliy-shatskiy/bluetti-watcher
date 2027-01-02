using BluettiWatcher.Install;

namespace BluettiWatcher;

/// <summary>The command line of the exe: which command it is, the usage text, the argument errors.</summary>
internal static class Cli
{
    internal const string ErrorPrefix = "Bluetti Watcher: ";

    internal const string Usage = """
        Bluetti Watcher - reads a BLUETTI power station and switches the PC's power mode.

        Usage:
          BluettiWatcher.exe [options]          run the service
          BluettiWatcher.exe --cloud-login      sign in to the BLUETTI cloud and save the token file
          BluettiWatcher.exe power-mode <args>  the power-mode switch: on|off|status|eco|end|battery|prev-plan|gpu-task (power-mode\README.md)
          BluettiWatcher.exe hook               the Claude Code hook: a hook event on stdin, the power mode on stdout
          BluettiWatcher.exe --install          install or update the program for this user; run the exe of an unpacked release
          BluettiWatcher.exe --uninstall        remove the program; the settings and the history stay
          BluettiWatcher.exe --broker           the admin broker's run (the SYSTEM task BluettiWatcherBroker starts it)
          BluettiWatcher.exe --broker-update    the admin broker's exe replaced by the downloaded signed release's (elevated, from that exe only)
          BluettiWatcher.exe --broker-allow service|task|profile|inspector <name>   allow a target in the broker policy (elevated)
          BluettiWatcher.exe --help | --version

        Options:
          --config <file>        config file (default: <data dir>\config.json)
          --data-dir <dir>       data directory (default: %LOCALAPPDATA%\bluetti-watcher)
          --port <n>             port of the page on 127.0.0.1 (default: 18940)
          --flag <file>          power-mode flag file
          --power-mode <script>  path of power-mode.ps1
          --dry-run              decide and log; run no command, mode action or hibernation
          --no-tray              no notification-area icon and no Windows notifications
          --cloud-login          sign in to the BLUETTI cloud (opens the browser, prints no token)
          --version              print the version
          -h, --help, /?         print this text

        Options of --install:
          --dry-run              say every step and what is in the way; change nothing
          --port <n>             port of the page (default: the one it has, else 18940)
          --allow-downgrade      replace a newer version by this one
          --unattended           ask for nothing; write only the shortcuts that are there
          --repair               put a cut installation right; install nothing new

        Options of --uninstall:
          --delete-data          delete the settings and the history too
          --wake-only            remove only the task that wakes the PC during a power cut; the program stays

        Exit codes: 0 stopped, printed, token saved or hook run - 1 the login failed, or the broker refused - 2 could not run (bad arguments, port taken) - 3 Windows' SQLite older than 3.24.0.
        --install: 0 installed - 1 not installed - 2 could not run - 3 the new version did not answer, 4 a later step failed (both with --unattended) - 5 a newer version is installed - 6 installed, a later step failed.
        --uninstall: 0 removed - 1 something stayed - 2 nothing was changed.
        """;

    private static readonly HashSet<string> HelpTokens = new(["--help", "-h", "/?"], StringComparer.OrdinalIgnoreCase);

    /// <summary>The first line of <c>--version</c>.</summary>
    internal static string VersionText()
    {
        var v = typeof(Cli).Assembly.GetName().Version ?? new Version(1, 0, 0);
        return $"Bluetti Watcher {v.Major}.{v.Minor}.{Math.Max(v.Build, 0)}";
    }

    /// <summary>A help token anywhere wins over everything else on the line, whatever follows it.</summary>
    internal static CliRequest Parse(string[] args)
    {
        // The switch takes its own arguments, PowerShell style (power-mode.ps1 forwards them unchanged).
        if (args.Length > 0 && string.Equals(args[0], "power-mode", StringComparison.Ordinal)) return new CliRequest(CliAction.PowerMode);
        // The broker verbs take nothing else: a run of the SYSTEM task, an update, or one policy edit.
        if (args.Length == 1 && string.Equals(args[0], "--broker", StringComparison.Ordinal)) return new CliRequest(CliAction.Broker);
        if (args.Length == 1 && string.Equals(args[0], "--broker-update", StringComparison.Ordinal)) return new CliRequest(CliAction.BrokerUpdate);
        if (args.Length > 0 && string.Equals(args[0], "--broker-allow", StringComparison.Ordinal)) return new CliRequest(CliAction.BrokerAllow);
        if (args.Any(HelpTokens.Contains)) return new CliRequest(CliAction.Help);
        // The hook runs on every Claude Code event: whatever follows the word, it runs and exits 0 (an exit 2 blocks a prompt).
        if (args.Length > 0 && string.Equals(args[0], "hook", StringComparison.Ordinal)) return new CliRequest(CliAction.Hook);
        try
        {
            if (args.Length > 0 && ParseSetup(args[0], args[1..]) is { } setup) return setup;
            var flags = StationConfig.ParseArgs(args);
            if (flags.ContainsKey("version")) return new CliRequest(CliAction.Version);
            return new CliRequest(flags.ContainsKey("cloud-login") ? CliAction.CloudLogin : CliAction.Run);
        }
        catch (ArgumentException e)
        {
            return new CliRequest(CliAction.Error, e.Message);
        }
    }

    /// <summary>
    /// The setup commands; null for any other word. Each must be the first word of the line, so that a switch of the
    /// service never turns into an installation. An update command takes nothing else.
    /// </summary>
    private static CliRequest? ParseSetup(string command, string[] rest) => command switch
    {
        "--install" => new CliRequest(CliAction.Install, Install: InstallOptions.Parse(rest)),
        "--uninstall" => new CliRequest(CliAction.Uninstall, Uninstall: UninstallOptions.Parse(rest)),
        "--update-register" when rest.Length == 0 => new CliRequest(CliAction.UpdateRegister),
        "--update-run" when rest.Length == 0 => new CliRequest(CliAction.UpdateRun),
        _ => null,
    };

    /// <summary>
    /// Runs a command that is not the service. <see cref="CliOutcome.Exit"/> is null when the service is to run (with
    /// <see cref="CliOutcome.Config"/>); the login starts only for a line that asks for it and nothing else.
    /// </summary>
    internal static async Task<CliOutcome> ExecuteAsync(string[] args, TextWriter output, TextWriter error, SetupCommands setup, Func<StationConfig, Task<int>> login)
    {
        var request = Parse(args);
        switch (request.Action)
        {
            case CliAction.Help:
                await output.WriteLineAsync(Usage);
                return new CliOutcome(0, null);
            case CliAction.Version:
                await output.WriteLineAsync(VersionText());
                return new CliOutcome(0, null);
            case CliAction.Hook:
                return new CliOutcome(Hook.PowerModeHook.RunProcess(), null);
            case CliAction.PowerMode:
                if (!OperatingSystem.IsWindows()) return new CliOutcome(2, null);
                using (var powerMode = new PowerMode.PowerModeSwitch(PowerMode.PowerModeSwitch.CommandLineEnvironment(PowerMode.PowerModeSwitch.ProcessEnvironment()), output))
                {
                    int code = powerMode.Run(args[1..]);
                    await output.FlushAsync();
                    return new CliOutcome(code, null);
                }
            case CliAction.Broker:
                return new CliOutcome(OperatingSystem.IsWindows() ? await Modes.Broker.BrokerCommands.RunBrokerAsync(error) : 2, null);
            case CliAction.BrokerUpdate:
                return new CliOutcome(OperatingSystem.IsWindows() ? await Modes.Broker.BrokerCommands.UpdateAsync(output, error) : 2, null);
            case CliAction.BrokerAllow:
                return new CliOutcome(OperatingSystem.IsWindows() ? await Modes.Broker.BrokerCommands.AllowAsync(args, output, error) : 2, null);
            case CliAction.Install:
                return new CliOutcome(await setup.Install(request.Install!, output, error), null);   // Parse gives this action its options
            case CliAction.Uninstall:
                return new CliOutcome(await setup.Uninstall(request.Uninstall!, output, error), null);   // as above
            case CliAction.UpdateRegister:
                return new CliOutcome(await setup.UpdateRegister(output, error), null);
            case CliAction.UpdateRun:
                return new CliOutcome(await setup.UpdateRun(output, error), null);
            case CliAction.Error:
                await error.WriteLineAsync($"{ErrorPrefix}{request.Message}{Environment.NewLine}Try BluettiWatcher.exe --help");
                return new CliOutcome(2, null);
        }
        StationConfig config;
        try { config = StationConfig.Load(args); }
        catch (Exception e) when (e is ArgumentException or FormatException or OverflowException or System.Text.Json.JsonException or IOException)
        {
            await error.WriteLineAsync($"{ErrorPrefix}COULD NOT RUN: {e.Message}");
            return new CliOutcome(2, null);
        }
        if (request.Action == CliAction.CloudLogin) return new CliOutcome(await login(config), null);
        return new CliOutcome(null, config);
    }
}
