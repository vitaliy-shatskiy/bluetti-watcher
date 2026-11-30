using BluettiWatcher.Io;

namespace BluettiWatcher.PowerMode;

/// <summary>
/// Runs a power-mode command (the arguments after <c>power-mode</c>) and answers like a finished child process; the
/// environment given is added to (or overrides) this process's environment for the command.
/// </summary>
internal interface IPowerModeRunner
{
    Task<ProcessResult> RunAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct, IReadOnlyDictionary<string, string>? env = null);
}
