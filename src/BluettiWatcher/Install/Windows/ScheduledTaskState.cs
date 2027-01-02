namespace BluettiWatcher.Install.Windows;

/// <summary>taskschd.h TASK_STATE.</summary>
internal enum ScheduledTaskState
{
    Unknown = 0,
    Disabled = 1,
    Queued = 2,
    Ready = 3,
    Running = 4,
}
