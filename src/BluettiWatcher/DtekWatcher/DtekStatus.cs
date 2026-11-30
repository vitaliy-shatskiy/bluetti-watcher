namespace BluettiWatcher.DtekWatcher;

/// <summary>How a read ended. A failure is a value, never an exception. Refused = a request or an answer the module will not take.</summary>
internal enum DtekStatus { Ok, Network, Blocked, Format, Refused }
