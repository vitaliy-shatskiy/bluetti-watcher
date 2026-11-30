namespace BluettiWatcher.Http;

internal sealed record HttpRequest(string Method, string Path, IReadOnlyDictionary<string, string> Query,
    IReadOnlyDictionary<string, string> Headers, byte[] Body)
{
    /// <summary>When its connection was accepted (<see cref="System.Diagnostics.Stopwatch"/> timestamp): the server's <see cref="MiniHttpServer.RequestLimit"/> counts from it.</summary>
    public long StartedAt { get; init; } = System.Diagnostics.Stopwatch.GetTimestamp();
}
