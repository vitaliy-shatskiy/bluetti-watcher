namespace BluettiWatcher.Install;

/// <summary>The line <c>--uninstall [--delete-data]</c>; without the switch the settings and the history stay.</summary>
internal sealed record UninstallOptions(bool DeleteData = false)
{
    private static readonly HashSet<string> Switches = new(["delete-data"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> NoValues = [];

    /// <summary>The arguments after <c>--uninstall</c>; throws <see cref="ArgumentException"/> naming the one that is wrong.</summary>
    public static UninstallOptions Parse(string[] args) =>
        new(StationConfig.ParseArgs(args, Switches, NoValues).ContainsKey("delete-data"));
}
