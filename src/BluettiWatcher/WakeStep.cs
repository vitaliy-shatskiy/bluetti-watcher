namespace BluettiWatcher;

/// <summary>What the service does after a poll, for the wake.</summary>
internal enum WakeStep
{
    None,
    /// <summary>The timer woke the PC and this accepted reading is on battery at or under hibernateAt: hibernate at once.</summary>
    LowOnBattery,
    /// <summary>The timer woke the PC and no reading was accepted for <c>wakeReadSec</c>: hibernate without one.</summary>
    NoReading,
}
