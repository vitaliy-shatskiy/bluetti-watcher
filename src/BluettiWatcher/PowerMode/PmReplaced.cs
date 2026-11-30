namespace BluettiWatcher.PowerMode;

/// <summary>What an emergency from the station replaced: the user's eco.</summary>
internal sealed record PmReplaced(string Since, string Until, DateTimeOffset UntilAt);
