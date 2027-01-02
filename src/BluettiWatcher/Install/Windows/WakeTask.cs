namespace BluettiWatcher.Install.Windows;

/// <summary>The disabled task that wakes the PC out of a hibernation in a power cut; its action does nothing.</summary>
internal static class WakeTask
{
    /// <summary>
    /// Registers it and reads it back; null when it is right, else why not, and the wrong one is deleted again. A task of
    /// that name that is not ours is left alone and named. Never throws.
    /// </summary>
    public static string? Register(IScheduledTasks tasks, string name, string userSid) => throw new NotSupportedException();

    /// <summary>Deletes it when it is ours; null when it is gone, else why not. Never throws.</summary>
    public static string? Remove(IScheduledTasks tasks, string name, string userSid) => throw new NotSupportedException();
}
