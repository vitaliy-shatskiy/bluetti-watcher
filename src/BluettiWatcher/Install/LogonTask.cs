using System.Globalization;
using System.Security;
using System.Xml;
using System.Xml.Linq;

namespace BluettiWatcher.Install;

/// <summary>The definition of the scheduled task that runs the service.</summary>
internal static class LogonTask
{
    /// <summary>
    /// The service as the user, in the user's own session and never elevated, whoever registers it. Restart on failure covers
    /// a run that does not start, not a process that ended: the second trigger brings that back within 5 minutes, and with
    /// IgnoreNew it leaves a running one alone.
    /// </summary>
    public static string Xml(InstallPaths paths, int port, string userSid, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(paths);
        string start = now.AddMinutes(1).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Bluetti Watcher: reads the BLUETTI power station once a minute, read only; dashboard on 127.0.0.1</Description></RegistrationInfo>
              <Triggers>
                <LogonTrigger><Enabled>true</Enabled><UserId>{userSid}</UserId></LogonTrigger>
                <TimeTrigger><Repetition><Interval>PT5M</Interval></Repetition><StartBoundary>{start}</StartBoundary><Enabled>true</Enabled></TimeTrigger>
              </Triggers>
              <Principals><Principal id="Author"><UserId>{userSid}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RestartOnFailure><Interval>PT1M</Interval><Count>999</Count></RestartOnFailure>
                <Enabled>true</Enabled>
                <Hidden>true</Hidden>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
              </Settings>
              <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(paths.ServiceExe)}</Command><Arguments>--port {port.ToString(CultureInfo.InvariantCulture)}</Arguments><WorkingDirectory>{SecurityElement.Escape(paths.Data)}</WorkingDirectory></Exec></Actions>
            </Task>
            """;
    }

    /// <summary>The port the registered task gives the service; null when it names none.</summary>
    public static int? PortOf(string xml)
    {
        string arguments;
        try { arguments = XDocument.Parse(xml).Descendants().FirstOrDefault(e => string.Equals(e.Name.LocalName, "Arguments", StringComparison.Ordinal))?.Value ?? ""; }
        catch (XmlException) { return null; }
        string[] words = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int at = Array.FindIndex(words, w => string.Equals(w, "--port", StringComparison.OrdinalIgnoreCase));
        if (at < 0 || at + 1 >= words.Length) return null;
        return int.TryParse(words[at + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is > 0 and <= 65535 ? port : null;
    }
}
