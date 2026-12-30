namespace BluettiWatcher.Update;

/// <summary>The temporary task as the scheduler tells of it; <see cref="Idle"/> = registered, no run of it now.</summary>
internal enum UpdateTaskState { Unknown, None, Idle, Running }
