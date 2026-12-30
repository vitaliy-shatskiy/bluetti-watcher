namespace BluettiWatcher.DtekWatcher;

/// <summary>Everything the module keeps on disk (meta key <c>dtekWatcher</c>); the 30-day history has its own key (design.md §11 rule 12).</summary>
internal sealed class DtekSnapshot
{
    public DtekSchedule? Schedule { get; set; }
    public DtekHouse? House { get; set; }
    public DtekMatch Match { get; set; } = new();
    public DtekHint Hint { get; set; } = new();
    public DtekOpenCut? OpenCut { get; set; }
    /// <summary>The lateness of finished cuts, newest last. Kept under its own meta key, so damage there loses only this list.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public List<DtekLate> Late { get; set; } = [];
    /// <summary>The latest accepted day per Kyiv date, 30 days back (meta key <c>dtekWatcherHistory</c>, design.md §11 rule 12).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public List<DtekDay> History { get; set; } = [];
    /// <summary>The effective dataset URL the saved state was read from; null = a state saved before it was kept (design.md §11 rule 30).</summary>
    public string? SourceUrl { get; set; }

    public DateTimeOffset? DatasetTriedAt { get; set; }
    /// <summary>When the dataset's collector last checked the schedule in use and found it standing (design.md §11 rule 16).</summary>
    public DateTimeOffset? DatasetCheckedAt { get; set; }
    /// <summary>The dataset's announcement of emergency outages; null = it cannot tell whether the schedules hold (design.md §11 rule 34).</summary>
    public bool? Emergency { get; set; }
    /// <summary>The collection time of the answer <see cref="Emergency"/> was read from; null = never read (a state of 2.1.0 or older).</summary>
    public DateTimeOffset? EmergencyAt { get; set; }
    /// <summary>"" or the reason class of the dataset's running failure: network, format, failed, stale.</summary>
    public string DatasetError { get; set; } = "";
    public string DatasetDetail { get; set; } = "";
    /// <summary>The validator of the dataset answer last taken in, sent back to save traffic.</summary>
    public string? DatasetETag { get; set; }

    public DateTimeOffset? SiteTriedAt { get; set; }
    /// <summary>"" or the reason class of the site's running failure: network, blocked, format, failed, stale.</summary>
    public string SiteError { get; set; } = "";
    public string SiteDetail { get; set; } = "";
    /// <summary>Challenge answers in a row; from 24 on the site is tried every 6 hours.</summary>
    public int SiteBlocked { get; set; }

    public static DtekSnapshot Normalize(DtekSnapshot? s)
    {
        if (s is null) return new DtekSnapshot();
        s.Match ??= new DtekMatch();
        s.Hint = DtekHint.Sound(s.Hint);
        s.DatasetError ??= "";
        s.DatasetDetail ??= "";
        s.SiteError ??= "";
        s.SiteDetail ??= "";
        if (s.SiteBlocked < 0) s.SiteBlocked = 0;
        s.DatasetDetail = DtekParser.Clean(s.DatasetDetail, MaxDetail);
        s.SiteDetail = DtekParser.Clean(s.SiteDetail, MaxDetail);
        s.Schedule = Sound(s.Schedule);
        if (s.OpenCut is { } cut)
        {
            cut.Held = Sound(cut.Held);
            cut.PlanChanges = Math.Clamp(cut.PlanChanges, 0, DtekOpenCut.MaxPlanChanges);
        }
        if (s.House is { } h)
        {
            h.Queues = [.. (h.Queues ?? []).Where(q => q is { Length: > 0 and <= MaxName }).Take(DtekTime.MaxQueues)];
            h.Kind = DtekParser.Clean(h.Kind, DtekParser.MaxSiteText);
            h.StartText = DtekParser.Clean(h.StartText, DtekParser.MaxSiteText);
            h.EndText = DtekParser.Clean(h.EndText, DtekParser.MaxSiteText);
        }
        if (s.Match.Fixed is { Length: > MaxName }) s.Match = new DtekMatch();
        if (s.SourceUrl is { Length: > DtekConfig.MaxUrl }) s.SourceUrl = null;
        return s;
    }

    public const int MaxDetail = 300;
    internal const int MaxName = 16;
    /// <summary>A queue or a set of them as one name (dtekWatcher.group, a lateness entry): at most <see cref="DtekConfig.MaxSet"/> names of at most <see cref="MaxName"/> characters.</summary>
    internal static bool SoundSet(string name) => name.Length <= DtekConfig.MaxSet * (MaxName + 1) && DtekTime.Members(name) is { Count: > 0 and <= DtekConfig.MaxSet } m && m.All(q => q.Length is > 0 and <= MaxName);

    /// <summary>A saved schedule as one the arithmetic can take, or null: day keys in range, 24 cells a queue, bounded counts.</summary>
    private static DtekSchedule? Sound(DtekSchedule? sc)
    {
        if (sc is null) return null;
        sc.Update = DtekParser.Clean(sc.Update, DtekParser.MaxUpdateText);
        sc.Source = DtekParser.Clean(sc.Source, MaxName);
        bool sound = sc.Days is { Count: > 0 and <= DtekTime.MaxDays } && sc.Days.TrueForAll(d => d is { Start: >= 0 and <= DtekTime.MaxDayStart, Queues: { Count: <= DtekTime.MaxQueues } q }
            && q.All(kv => kv.Key is { Length: > 0 and <= MaxName } && kv.Value is { Length: 24 }));
        if (!sound) return null;
        sc.Days.Sort((a, b) => a.Start.CompareTo(b.Start));
        return sc;
    }
}
