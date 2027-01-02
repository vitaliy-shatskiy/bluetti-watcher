namespace BluettiWatcher.Install;

internal enum InstallMode
{
    /// <summary>Started by a person or the wizard.</summary>
    Attended,
    /// <summary><c>--unattended</c>, the service's own update: only the shortcuts that exist are written, no browser is no blocker.</summary>
    Unattended,
    /// <summary><c>--repair</c>, after an update that was cut: unattended, and nothing new is swapped in.</summary>
    Repair,
}
