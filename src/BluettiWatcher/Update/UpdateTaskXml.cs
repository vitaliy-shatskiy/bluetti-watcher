using System.Globalization;
using System.Security;

namespace BluettiWatcher.Update;

/// <summary>
/// The definition of the temporary task: the user, unelevated, at logon and every 5 minutes, on battery too, one instance.
/// </summary>
internal static class UpdateTaskXml
{
    private const string Description = "Bluetti Watcher: installs an update, or repairs one that a power loss cut; removes itself";

    /// <summary>
    /// The task runs <paramref name="exe"/> <c>--update-run</c> behind <c>conhost --headless</c>: the exe is a console program,
    /// and the scheduler would open a window for it. The time limit ends only conhost, never the exe behind it (that ends its
    /// own child after 4 minutes): it frees the task for its next run should the exe itself hang. No restart on failure: the
    /// 5-minute trigger is the next run.
    /// </summary>
    public static string Create(string exe, string workingDirectory, string userSid, DateTimeOffset start)
    {
        string conhost = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "conhost.exe");
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>{Description}</Description></RegistrationInfo>
              <Triggers>
                <LogonTrigger><Enabled>true</Enabled><UserId>{userSid}</UserId></LogonTrigger>
                <TimeTrigger>
                  <Repetition><Interval>PT5M</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition>
                  <StartBoundary>{start.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture)}</StartBoundary>
                  <Enabled>true</Enabled>
                </TimeTrigger>
              </Triggers>
              <Principals><Principal id="Author"><UserId>{userSid}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <StartWhenAvailable>true</StartWhenAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>true</Hidden>
                <ExecutionTimeLimit>PT5M</ExecutionTimeLimit>
              </Settings>
              <Actions Context="Author"><Exec>
                <Command>{SecurityElement.Escape(conhost)}</Command>
                <Arguments>{SecurityElement.Escape($"--headless \"{exe}\" --update-run")}</Arguments>
                <WorkingDirectory>{SecurityElement.Escape(workingDirectory)}</WorkingDirectory>
              </Exec></Actions>
            </Task>
            """;
    }
}
