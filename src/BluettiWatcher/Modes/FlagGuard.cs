namespace BluettiWatcher.Modes;

/// <summary>What a flag write of the modes engine leaves as it is, decided under the flag's lock.</summary>
internal enum FlagGuard
{
    /// <summary>Nothing: the word is written over any mode.</summary>
    None,
    /// <summary>An emergency that began after the write was decided.</summary>
    NewEmergency,
    /// <summary>That, and any emergency switched on by hand.</summary>
    NewOrManualEmergency,
    /// <summary>Everything but a word the service itself wrote.</summary>
    OnlyOverTheService,
}
