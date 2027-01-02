namespace BluettiWatcher.Install;

/// <summary>
/// The line <c>--uninstall [--delete-data | --wake-only]</c>: without a switch the settings and the history stay; with
/// <paramref name="WakeOnly"/> only the wake task goes and the program stays installed.
/// </summary>
internal sealed record UninstallOptions(bool DeleteData = false, bool WakeOnly = false)
{
    private static readonly HashSet<string> Switches = new(["delete-data", "wake-only"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> NoValues = [];

    /// <summary>The arguments after <c>--uninstall</c>; throws <see cref="ArgumentException"/> naming the one that is wrong.</summary>
    public static UninstallOptions Parse(string[] args)
    {
        var flags = StationConfig.ParseArgs(args, Switches, NoValues);
        var options = new UninstallOptions(flags.ContainsKey("delete-data"), flags.ContainsKey("wake-only"));
        return options is { DeleteData: true, WakeOnly: true } ? throw new ArgumentException("--delete-data and --wake-only exclude each other") : options;
    }
}
