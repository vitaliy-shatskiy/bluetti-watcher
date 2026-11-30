namespace BluettiWatcher.Io;

/// <summary>Runs one command line as given in the config: an executable and its arguments, no shell.</summary>
internal interface ICommandLineRunner
{
    Task<ProcessResult> RunLineAsync(string commandLine, TimeSpan timeout, CancellationToken ct, IReadOnlyDictionary<string, string>? env = null);
}
