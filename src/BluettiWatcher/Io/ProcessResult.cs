namespace BluettiWatcher.Io;

internal sealed record ProcessResult(int ExitCode, IReadOnlyList<string> Lines, bool TimedOut);
