namespace BluettiWatcher.Io;

/// <summary>
/// Restarts the service by stopping it cleanly with <see cref="ExitCode"/>: the logon task BluettiWatcher starts it again
/// on its 5-minute repeat trigger (its RestartCount may do so within a minute on a non-zero exit; not relied on).
/// </summary>
internal sealed class StopRestarter(Action stop) : IServiceRestarter
{
    /// <summary>The exe's exit code after a self-restart (Cli.Usage, configuration.md).</summary>
    public const int ExitCode = 4;
    private volatile bool _requested;

    /// <summary>True once a restart stopped the service: it exits with <see cref="ExitCode"/>.</summary>
    public bool Requested => _requested;

    public string? Restart()
    {
        _requested = true;
        stop();
        return null;
    }
}
