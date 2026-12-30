namespace BluettiWatcher.Update;

/// <summary>What asking for the latest release's <c>update.json</c> gave.</summary>
internal closed record FeedAnswer
{
    /// <summary>A signed release; <paramref name="UpdateJson"/> is the file as it came, kept beside the zip.</summary>
    internal sealed record Found(ReleaseManifest Manifest, ReadOnlyMemory<byte> UpdateJson) : FeedAnswer;

    /// <summary>No release, or the latest one is not signed yet: no offer and no error.</summary>
    internal sealed record NoRelease : FeedAnswer;

    /// <summary>GitHub did not answer, or limits the requests; <paramref name="Detail"/> is for the log.</summary>
    internal sealed record NoAnswer(string Detail) : FeedAnswer;

    /// <summary>An update.json this version does not trust.</summary>
    internal sealed record Refused(PageNote Problem) : FeedAnswer;
}
