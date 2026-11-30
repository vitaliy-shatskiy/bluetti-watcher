namespace BluettiWatcher.Io;

internal static class FlagReaderExtensions
{
    /// <summary>
    /// <see cref="IFlagReader.Read"/> on a thread of its own: the read waits on the writers' named mutex (up to 5 s), which
    /// is thread-affine and synchronous, so it must not hold a thread-pool thread the service's requests and loops share.
    /// </summary>
    public static Task<PowerModeFlag?> ReadOffPoolAsync(this IFlagReader reader, DateTimeOffset now) =>
        Task.Factory.StartNew(() => reader.Read(now), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}
