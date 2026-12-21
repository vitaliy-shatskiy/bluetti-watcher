namespace BluettiWatcher.Modes;

/// <summary>What becomes of a plan or GPU limit a direct eco recorded in the flag.</summary>
internal enum DebtStep
{
    /// <summary>Stays recorded (nothing owed, or the machine could not be read).</summary>
    Keep,
    /// <summary>No longer owed: the engine's journal restores it, or it is back already.</summary>
    Drop,
    /// <summary>The switch puts it back now; it stays recorded when that fails.</summary>
    Pay,
}
