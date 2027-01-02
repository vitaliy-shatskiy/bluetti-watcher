using System.Security.Principal;
using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>A task of this test alone in the real Task Scheduler: a name of its own, an action that does nothing but wait, deleted at the end.</summary>
internal sealed class TestTask : IDisposable
{
    public string Name { get; } = "BluettiWatcherTest-" + Guid.NewGuid();
    public WindowsScheduledTasks Tasks { get; } = new();

    private static string UserSid
    {
        get
        {
            using var me = WindowsIdentity.GetCurrent();
            return me.User!.Value;   // a process token always names its user
        }
    }

    /// <summary>Administrators, SYSTEM and the user: full control.</summary>
    public static string Sddl => $"D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;FA;;;{UserSid})";

    /// <summary>Disabled, with a time trigger in the past for each <paramref name="triggers"/>; the action, without a window, waits for <paramref name="seconds"/>.</summary>
    public static string Xml(int triggers = 1, int seconds = 1)
    {
        string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string trigger = "<TimeTrigger><StartBoundary>2026-01-01T00:00:00</StartBoundary><Enabled>true</Enabled></TimeTrigger>";
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>A test of Bluetti Watcher; it does nothing and can be deleted</Description></RegistrationInfo>
              <Triggers>{string.Concat(Enumerable.Repeat(trigger, triggers))}</Triggers>
              <Principals><Principal id="Author"><UserId>{UserSid}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <Enabled>false</Enabled>
                <Hidden>true</Hidden>
                <ExecutionTimeLimit>PT1M</ExecutionTimeLimit>
              </Settings>
              <Actions Context="Author"><Exec><Command>{system}\conhost.exe</Command><Arguments>--headless "{system}\ping.exe" -n {seconds + 1} 127.0.0.1</Arguments></Exec></Actions>
            </Task>
            """;
    }

    public void Dispose() => Tasks.Delete(Name);
}
