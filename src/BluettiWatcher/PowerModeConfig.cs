namespace BluettiWatcher;

/// <summary>Config section <c>powerMode</c>; every value not set takes its default.</summary>
internal sealed class PowerModeConfig
{
    /// <summary>power-mode.ps1; not set = beside the install, <c>&lt;exe dir&gt;\..\power-mode\power-mode.ps1</c>.</summary>
    public string? Script { get; set; }
    /// <summary>The flag file (POWER_MODE_FILE).</summary>
    public string? FlagPath { get; set; }
    /// <summary>The flag's named mutex (POWER_MODE_MUTEX).</summary>
    public string? Mutex { get; set; }
    /// <summary>The scheduled-task prefix (POWER_MODE_TASK_PREFIX).</summary>
    public string? TaskPrefix { get; set; }
    /// <summary>Accounts that may also read the flag's folder (POWER_MODE_EXTRA_READERS); default none.</summary>
    public List<string> ExtraReaders { get; set => field = value ?? []; } = [];
}
