using BluettiWatcher.Storage;

namespace BluettiWatcher.DtekWatcher;

internal sealed class DtekStore(StationStore store) : IDtekStore
{
    public string? GetMeta(string key) => store.GetMeta(key);
    public void SetMeta(string key, string value) => store.SetMeta(key, value);
    public void AddEvent(DateTimeOffset at, string kind, string detail) => store.AddEvent(at, kind, detail);
}
