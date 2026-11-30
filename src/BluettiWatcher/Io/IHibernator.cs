namespace BluettiWatcher.Io;

internal interface IHibernator
{
    /// <summary>true = the hibernation command succeeded.</summary>
    Task<bool> HibernateAsync(CancellationToken ct);
}
