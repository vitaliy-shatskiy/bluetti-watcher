namespace BluettiWatcher.DtekWatcher;

/// <summary>What the module keeps and tells through the host's store. A seam, so a failing store is testable.</summary>
internal interface IDtekStore
{
    string? GetMeta(string key);
    void SetMeta(string key, string value);
    void AddEvent(DateTimeOffset at, string kind, string detail);
}
