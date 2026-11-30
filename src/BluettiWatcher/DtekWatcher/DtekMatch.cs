namespace BluettiWatcher.DtekWatcher;

/// <summary>The queue search: a candidate with its matching cuts in a row, and the queue once fixed.</summary>
internal sealed class DtekMatch
{
    public string? Fixed { get; set; }
    public string? Candidate { get; set; }
    public int Count { get; set; }
}
