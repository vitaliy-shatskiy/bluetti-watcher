namespace BluettiWatcher.Io;

internal interface IProcessRunner
{
    /// <summary>Runs <paramref name="exe"/>; <paramref name="env"/> adds to (or overrides) the child's environment.</summary>
    Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct, IReadOnlyDictionary<string, string>? env = null);
}
