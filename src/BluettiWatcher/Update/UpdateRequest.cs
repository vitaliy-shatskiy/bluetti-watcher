namespace BluettiWatcher.Update;

/// <summary>
/// <c>request.json</c> as the service writes it; renamed to <c>running.json</c> it also keeps what the run has come to, for
/// the run after a power loss. An <see cref="Outcome"/> is decided once and repeated until the result is handed over.
/// </summary>
internal sealed record UpdateRequest(Version Version, int Port, DateTimeOffset RequestedAt)
{
    public Version? From { get; init; }
    public string? Outcome { get; init; }
    public string? Reason { get; init; }
    public string? Warning { get; init; }
}
