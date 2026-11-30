namespace BluettiWatcher.DtekWatcher;

/// <summary>The site's last answer for the house: its queues and, while it has one, the current outage as the site words it.</summary>
internal sealed class DtekHouse
{
    public string[] Queues { get; set; } = [];
    public DateTimeOffset FetchedAt { get; set; }
    public string Kind { get; set; } = "";
    public string StartText { get; set; } = "";
    public string EndText { get; set; } = "";
}
