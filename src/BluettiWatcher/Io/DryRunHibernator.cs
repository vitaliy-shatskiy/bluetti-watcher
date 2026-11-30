namespace BluettiWatcher.Io;

/// <summary>Dry run: logs what it would do and never hibernates.</summary>
internal sealed class DryRunHibernator(Action<string> log) : IHibernator
{
    public Task<bool> HibernateAsync(CancellationToken ct)
    {
        log("dry run, would run: shutdown.exe /h");
        return Task.FromResult(false);
    }
}
