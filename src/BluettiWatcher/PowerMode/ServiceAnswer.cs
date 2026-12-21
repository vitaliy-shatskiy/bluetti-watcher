namespace BluettiWatcher.PowerMode;

/// <summary>What the running service said to a request of the command line.</summary>
/// <param name="Status">The HTTP status; <see cref="NoService"/> = nothing listens; <see cref="NoAnswer"/> = asked, and what became of it is not known.</param>
/// <param name="Body">The answer's text, or why there is none.</param>
internal sealed record ServiceAnswer(int Status, string Body)
{
    public const int NoService = 0;
    public const int NoAnswer = -1;
}
