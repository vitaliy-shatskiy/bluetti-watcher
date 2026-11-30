namespace BluettiWatcher.DtekWatcher;

internal interface IDtekSource : IDisposable
{
    /// <summary>Reads the dataset, sending <paramref name="etag"/> back when there is one. Never throws for a failed read.</summary>
    Task<DtekDatasetResult> DatasetAsync(string? etag, CancellationToken ct);

    /// <summary>Reads the site's schedule page and, with <paramref name="withHouse"/>, the configured address. Never throws for a failed read.</summary>
    Task<DtekFetch> SiteAsync(bool withHouse, CancellationToken ct);
}
