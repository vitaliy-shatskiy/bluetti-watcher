namespace BluettiWatcher.DtekWatcher;

/// <summary>GET /api/settings/outage-schedule: the page's URL ("" = none), the URL in force, the module on, the last dataset read and its error class.</summary>
internal sealed record DtekSourceView(string Url, string EffectiveUrl, bool Enabled, DateTimeOffset? TriedAt, string Error);
