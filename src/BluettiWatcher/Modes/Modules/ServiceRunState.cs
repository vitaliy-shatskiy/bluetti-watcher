namespace BluettiWatcher.Modes.Modules;

/// <summary>A service's run state as the service manager reports it (SERVICE_STATUS.dwCurrentState).</summary>
internal enum ServiceRunState
{
    Stopped = 1,
    StartPending = 2,
    StopPending = 3,
    Running = 4,
    ContinuePending = 5,
    PausePending = 6,
    Paused = 7,
}
