using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Install;

/// <summary>What a registered task runs: its program and arguments, both empty when its XML names no program.</summary>
internal sealed partial record UninstallTask(string Command, string Arguments)
{
    public static UninstallTask Parse(string xml)
    {
        try
        {
            var exec = XDocument.Parse(xml).Descendants().FirstOrDefault(e => IsNamed(e, "Exec"));
            string Text(string name) => Environment.ExpandEnvironmentVariables(exec?.Elements().FirstOrDefault(e => IsNamed(e, name))?.Value.Trim() ?? "");
            return new UninstallTask(Text("Command").Trim('"'), Text("Arguments"));
        }
        catch (XmlException) { return new UninstallTask("", ""); }   // not a task of ours
    }

    /// <summary>The program lies in the folder.</summary>
    public bool RunsFrom(string folder) => Path.IsPathFullyQualified(Command) && WindowsFolderProcesses.IsUnder(Path.GetFullPath(Command), folder);

    /// <summary>The program lies in the folder, or is given a file there (conhost or PowerShell with a script of ours).</summary>
    public bool RunsFileOf(string folder) =>
        RunsFrom(folder) || Arguments.Contains(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>The action of the wake task, which does nothing: System32's conhost with cmd /d /c exit 0.</summary>
    public bool IsWakeAction => string.Equals(Command, InSystem("conhost.exe"), StringComparison.OrdinalIgnoreCase)
        && string.Equals(Arguments, $"--headless \"{InSystem("cmd.exe")}\" /d /c exit 0", StringComparison.OrdinalIgnoreCase);

    private static string InSystem(string exe) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), exe);

    /// <summary>The <c>--port</c> of its command line; null = none.</summary>
    public int? Port => PortPattern().Match(Arguments) is { Success: true } found
        && int.TryParse(found.Groups["port"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is > 0 and <= 65535 ? port : null;

    [GeneratedRegex(@"(^|\s)--port\s+(?<port>\d{1,5})(\s|$)", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, RegexTimeout.MatchTimeoutMs)]
    private static partial Regex PortPattern();

    private static bool IsNamed(XElement e, string name) => string.Equals(e.Name.LocalName, name, StringComparison.Ordinal);
}
