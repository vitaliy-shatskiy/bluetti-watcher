using System.Globalization;

namespace BluettiWatcher.Install;

/// <summary>
/// The line <c>--install [--unattended|--repair] [--port n] [--dry-run] [--allow-downgrade]</c>.
/// <paramref name="Port"/> is null when the line names none: the installed task's port is then the one to keep.
/// </summary>
internal sealed record InstallOptions(InstallMode Mode = InstallMode.Attended, int? Port = null, bool DryRun = false, bool AllowDowngrade = false)
{
    private static readonly HashSet<string> Switches = new(["unattended", "repair", "dry-run", "allow-downgrade"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Values = new(["port"], StringComparer.OrdinalIgnoreCase);

    /// <summary>The arguments after <c>--install</c>; throws <see cref="ArgumentException"/> naming the one that is wrong.</summary>
    public static InstallOptions Parse(string[] args)
    {
        var flags = StationConfig.ParseArgs(args, Switches, Values);
        bool repair = flags.ContainsKey("repair");
        if (repair && flags.ContainsKey("unattended")) throw new ArgumentException("--unattended and --repair exclude each other");
        int? port = null;
        if (flags.TryGetValue("port", out string? text))
        {
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number is < 1 or > 65535)
                throw new ArgumentException($"--port must be a number from 1 to 65535 (it is '{text}')");
            port = number;
        }
        var mode = repair ? InstallMode.Repair : flags.ContainsKey("unattended") ? InstallMode.Unattended : InstallMode.Attended;
        return new InstallOptions(mode, port, flags.ContainsKey("dry-run"), flags.ContainsKey("allow-downgrade"));
    }
}
