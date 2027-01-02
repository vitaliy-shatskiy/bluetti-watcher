namespace BluettiWatcher.Install.Windows;

/// <summary>The access list of the logon task and of the wake task: Administrators, SYSTEM and the user, full control.</summary>
internal static class TaskAccess
{
    /// <summary>The list to register a task with.</summary>
    public static string FullControl(string userSid) => throw new NotSupportedException();

    /// <summary>Null when the list read back gives those three full control and others reading at most; else why not.</summary>
    public static string? Problem(string sddl, string userSid) => throw new NotSupportedException();

    /// <summary>Gives the user full control of a registered task and reads it back; null when it has it, else why not. Never throws.</summary>
    public static string? Grant(IScheduledTasks tasks, string name, string userSid) => throw new NotSupportedException();
}
