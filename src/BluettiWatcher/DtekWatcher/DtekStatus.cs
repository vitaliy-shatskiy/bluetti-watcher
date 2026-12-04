namespace BluettiWatcher.DtekWatcher;

/// <summary>How a read ended. A failure is a value, never an exception. Refused = a request or an answer the module will not take.
/// Stale = a sound answer whose days are all past: the source stopped updating.</summary>
internal enum DtekStatus { Ok, Network, Blocked, Format, Refused, Stale }
