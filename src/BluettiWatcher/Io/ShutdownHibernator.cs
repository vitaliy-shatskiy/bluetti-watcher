namespace BluettiWatcher.Io;

/// <summary><c>shutdown /h</c>, windowless.</summary>
internal sealed class ShutdownHibernator(IProcessRunner runner, Action<string> log) : IHibernator
{
    public async Task<bool> HibernateAsync(CancellationToken ct)
    {
        var r = await runner.RunAsync("shutdown.exe", ["/h"], TimeSpan.FromSeconds(30), ct);
        log($"shutdown /h -> exit {r.ExitCode}");
        return r.ExitCode == 0 && !r.TimedOut;
    }
}
