namespace BluettiWatcher.DtekWatcher;

/// <summary>One read of the site: the page always, the house when it was asked for and the page gave a session.</summary>
internal sealed record DtekFetch(DtekPageResult Page, DtekHouseResult? House);
