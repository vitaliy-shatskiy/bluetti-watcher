namespace BluettiWatcher.Io;

/// <summary>
/// The scheduled task that wakes the hibernated PC (WakeToRun, a no-op action, the user's account, no elevation).
/// The installation registers it disabled; the service only sets its time and turns it on or off.
/// </summary>
internal interface IWakeTask
{
    /// <summary>Sets the task's one trigger to <paramref name="at"/> and enables it. Never throws for a failed command.</summary>
    Task<WakeTaskResult> ArmAsync(DateTimeOffset at, CancellationToken ct);

    /// <summary>
    /// Disables the task; a task that is not registered is nothing to turn off (Ok). Never throws for a failed command.
    /// <paramref name="beforeHibernate"/>: it holds a hibernation, so it gets the arm's short timeout.
    /// </summary>
    Task<WakeTaskResult> DisarmAsync(CancellationToken ct, bool beforeHibernate = false);
}
