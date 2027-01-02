namespace BluettiWatcher.Install.Windows;

/// <summary>
/// The tasks of the Task Scheduler's root folder, by name, with the user's own rights. Every call is synchronous and asks
/// the scheduler's service. A call Windows refuses throws <see cref="System.ComponentModel.Win32Exception"/>
/// (NativeErrorCode 2: no such task, 5: access denied); a name that is not a plain task name throws
/// <see cref="ArgumentException"/>.
/// </summary>
internal interface IScheduledTasks
{
    /// <summary>The task as registered; null when there is none of that name.</summary>
    ScheduledTaskInfo? Read(string name);

    /// <summary>
    /// Registers the task from its XML, replacing one of that name, for an interactive token (no stored password).
    /// <paramref name="sddl"/> is its access list; Windows adds the entry of the account the task runs as.
    /// </summary>
    void Register(string name, string xml, string sddl);

    /// <summary>Replaces the access list of the task; nothing is added to it.</summary>
    void SetSecurity(string name, string sddl);

    void SetEnabled(string name, bool enabled);

    /// <summary>
    /// Sets the time of the task's one time trigger (read back, the scheduler shows the same instant in an offset of its
    /// own) and turns the trigger on; the task's enabled flag and access list stay. Throws
    /// <see cref="InvalidOperationException"/> when the task has any other triggers.
    /// </summary>
    void SetTriggerTime(string name, DateTimeOffset at);

    /// <summary>Starts the task now; a disabled one is refused.</summary>
    void Start(string name);

    /// <summary>Ends every running instance; none running is no error.</summary>
    void Stop(string name);

    /// <summary>False when there was no such task.</summary>
    bool Delete(string name);
}
