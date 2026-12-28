using System.Text.Json.Serialization;

namespace BluettiWatcher.DtekWatcher;

/// <summary>
/// <c>dtekWatcher</c> in config.json. The house's queues and address live only in the data directory.
/// Decision code never reads this (design.md §11 rule 2).
/// </summary>
internal sealed class DtekConfig
{
    public const string DefaultHost = "www.dtek-krem.com.ua";
    public const string DefaultDatasetUrl = "https://raw.githubusercontent.com/uapowerguardkit/outage-data-ua/main/data/kyiv-region.json";

    public const int DefaultMinCutMin = 15;
    public const int MaxMinCutMin = 1440;

    /// <summary>false = the module is off and no request is ever made.</summary>
    public bool Enabled { get; set; }
    /// <summary>The primary source: a public dataset with the same schedule as the site's page.</summary>
    public string DatasetUrl { get; set; } = DefaultDatasetUrl;
    /// <summary>The schedule is stale when its source last confirmed it longer ago than this (design.md §11 rule 16).</summary>
    public int StaleAfterMin { get; set; } = 90;
    /// <summary>
    /// A real cut shorter than this many minutes counts for no statistic: not the usual lateness, not the queue search, not the
    /// manual queue's hint (design.md §11 rule 29). 0 = every cut counts. Exactly the minimum counts.
    /// </summary>
    public int MinCutMin { get; set; } = DefaultMinCutMin;
    /// <summary>The house's queues such as GPV1.1; without them the site's address answer names them.</summary>
    public string[]? Queues { get; set; }
    /// <summary>
    /// The house's queue, a hint the real cuts can refute: one queue (<c>"GPV1.1"</c>) or a set the house loses power for
    /// all of (<c>["GPV1.1", "GPV2.1"]</c>, held as <c>"GPV1.1+GPV2.1"</c>: its planned outage is the union).
    /// </summary>
    [JsonConverter(typeof(QueueSetConverter))]
    public string? Group { get; set; }
    /// <summary>false (the default) = the distributor's site is never asked; true = it is read as a browser would.</summary>
    public bool Site { get; set; }
    /// <summary>The site's host: with the dataset's, the only hosts a request may go to.</summary>
    public string Host { get; set; } = DefaultHost;
    /// <summary>The address, for the site only; optional.</summary>
    public string City { get; set; } = "";
    public string Street { get; set; } = "";
    public string House { get; set; } = "";

    /// <summary>The site can be asked about the house.</summary>
    public bool HasAddress => !string.IsNullOrWhiteSpace(City) && !string.IsNullOrWhiteSpace(Street) && !string.IsNullOrWhiteSpace(House);

    /// <summary><see cref="MinCutMin"/> as a span; out-of-range values are clamped (<see cref="Problem"/> reports them).</summary>
    public TimeSpan MinCut => TimeSpan.FromMinutes(Math.Clamp(MinCutMin, 0, MaxMinCutMin));

    /// <summary>The dataset's address; null when <see cref="DatasetUrl"/> is no plain https one.</summary>
    public Uri? DatasetUri() => HttpsUri(DatasetUrl);

    private static Uri? HttpsUri(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && string.Equals(u.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal) && u.IsDefaultPort && u.UserInfo.Length == 0 ? u : null;

    /// <summary>The longest dataset URL the page may save.</summary>
    public const int MaxUrl = 2048;

    /// <summary>
    /// Why the page's dataset URL is refused, with the code the page translates (design.md §11 rule 31); null = it may be saved.
    /// The rules of <see cref="DatasetUri"/>, a DNS host name that is not <c>localhost</c> or under <c>.localhost</c>, at most 2048 characters.
    /// </summary>
    public static PageNote? SourceRefusal(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (url.Length > MaxUrl) return new(PageCodes.OutageUrlLong, $"the address is over {MaxUrl} characters");
        if (HttpsUri(url) is not { } uri) return new(PageCodes.OutageUrlHttps, "the address must be https, on the default port, with no user part");
        string host = uri.Host.TrimEnd('.');
        bool local = host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
        return Uri.CheckHostName(host) != UriHostNameType.Dns || local ? new(PageCodes.OutageUrlHost, "the host must be a public name, not an IP address or localhost") : null;
    }

    /// <summary>This section with the page's dataset URL in force: the module on, every other value as configured (design.md §11 rule 8).</summary>
    public DtekConfig WithSource(string url) => new()
    {
        Enabled = true, DatasetUrl = url, StaleAfterMin = StaleAfterMin, MinCutMin = MinCutMin, Queues = Queues, Group = Group, Site = Site, Host = Host,
        City = City, Street = Street, House = House,
    };

    /// <summary>The most queues a set in <see cref="Group"/> may name.</summary>
    public const int MaxSet = 4;

    /// <summary>Why an enabled module cannot run; null when it can.</summary>
    public string? Problem()
    {
        if (DatasetUri() is null) return "dtekWatcher.datasetUrl must be an https address";
        if (string.Equals(Group, QueueSetConverter.Unreadable, StringComparison.Ordinal)) return "dtekWatcher.group must be a queue name or an array of queue names";
        if (Group is { } g && DtekTime.Members(g) is { } members && (members.Count > MaxSet || members.Any(m => m.Length > DtekSnapshot.MaxName)))
            return $"dtekWatcher.group takes at most {MaxSet} queues of at most {DtekSnapshot.MaxName} characters";
        if (MinCutMin is < 0 or > MaxMinCutMin) return $"dtekWatcher.minCutMin must be from 0 to {MaxMinCutMin}";
        return Uri.CheckHostName(Host) == UriHostNameType.Dns ? null : "dtekWatcher.host must be a plain host name";
    }
}
