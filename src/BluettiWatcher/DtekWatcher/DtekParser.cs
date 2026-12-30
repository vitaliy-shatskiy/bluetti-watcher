using System.Globalization;
using System.Text.Json;

namespace BluettiWatcher.DtekWatcher;

/// <summary>
/// Pure: the schedule page -> <see cref="DtekSchedule"/>, the address answer -> <see cref="DtekHouse"/>. A challenge page
/// is "blocked" and an answer that does not fit is "format": neither is ever read as "no outages".
/// </summary>
internal static class DtekParser
{
    private const string FactName = "DisconSchedule.fact";
    private const string CsrfMeta = "name=\"csrf-token\"";
    private static readonly string[] BlockMarkers = ["_Incapsula_Resource", "Incapsula incident", "Request unsuccessful"];
    private const int MaxQueues = DtekTime.MaxQueues;
    public const int MaxUpdateText = 40;
    public const int MaxSiteText = 120;

    /// <summary>A queue name as the distributor writes it: GPV, one or two digits, a dot, one or two digits.</summary>
    public static bool IsQueue(string? name)
    {
        if (name is not { Length: >= 6 and <= 8 } || !name.StartsWith("GPV", StringComparison.Ordinal)) return false;
        int dot = name.IndexOf('.', StringComparison.Ordinal);
        return dot is 4 or 5 && name.Length - dot - 1 is 1 or 2 && name.AsSpan(3, dot - 3).IndexOfAnyExceptInRange('0', '9') < 0 && name.AsSpan(dot + 1).IndexOfAnyExceptInRange('0', '9') < 0;
    }

    /// <summary>A text of a source as it may be stored and shown: no control characters, at most <paramref name="max"/> long.</summary>
    public static string Clean(string? text, int max)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string kept = string.Concat(text.Where(c => !char.IsControl(c))).Trim();
        return kept.Length <= max ? kept : kept[..max];
    }

    /// <summary>
    /// Reads the page line by line and keeps only the token and the schedule line, so the page itself is never held in
    /// memory. Stops reading once both are found.
    /// </summary>
    public static async Task<DtekPageResult> ParsePageAsync(TextReader page, CancellationToken ct)
    {
        string? csrf = null, fact = null;
        bool marker = false, any = false;
        while (await page.ReadLineAsync(ct) is { } line)
        {
            any |= line.Length > 0;
            if (csrf is null && line.Contains(CsrfMeta, StringComparison.Ordinal)) csrf = Attribute(line, "content");
            if (fact is null && line.Contains(FactName, StringComparison.Ordinal)) fact = line;
            if (!marker) marker = BlockMarkers.Any(m => line.Contains(m, StringComparison.Ordinal));
            if (csrf is not null && fact is not null) break;
        }
        return PageOf(csrf, fact, marker, any);
    }

    /// <summary>What the lines kept from the page make of it: the schedule, or why it is blocked or of another format.</summary>
    private static DtekPageResult PageOf(string? csrf, string? fact, bool marker, bool any)
    {
        if (fact is null)
        {
            // The site's own page carries the token even when the schedule moved; a challenge page carries neither.
            if (csrf is null && (marker || !any)) return new(DtekStatus.Blocked, null, null, marker ? "a challenge page instead of the schedule" : "an empty page");
            return new(DtekStatus.Format, null, csrf, $"no {FactName} on the page");
        }
        if (ParseFact(fact) is not { } schedule) return new(DtekStatus.Format, null, csrf, $"{FactName} is not the expected JSON");
        return csrf is null ? new(DtekStatus.Format, schedule, null, "no csrf-token on the page") : new(DtekStatus.Ok, schedule, csrf, "");
    }

    private static string? Attribute(string line, string name)
    {
        int meta = line.IndexOf(CsrfMeta, StringComparison.Ordinal);
        int open = line.LastIndexOf('<', meta);
        int close = line.IndexOf('>', meta);
        if (open < 0 || close < 0) return null;
        string tag = line[open..close];
        int at = tag.IndexOf(name + "=\"", StringComparison.Ordinal);
        if (at < 0) return null;
        at += name.Length + 2;
        int end = tag.IndexOf('"', at);
        return end > at ? tag[at..end] : null;
    }

    /// <summary>The object assigned on the line, cut at its closing brace (strings respected); null when it does not close.</summary>
    private static ReadOnlyMemory<char>? AssignedObject(string line)
    {
        int at = line.IndexOf(FactName, StringComparison.Ordinal) + FactName.Length;
        while (at < line.Length && char.IsWhiteSpace(line[at])) at++;
        if (at >= line.Length || line[at] != '=') return null;
        at++;
        while (at < line.Length && char.IsWhiteSpace(line[at])) at++;
        if (at >= line.Length || line[at] != '{') return null;
        return ClosedObject(line, at);
    }

    /// <summary>The object that opens at <paramref name="at"/>, up to its closing brace; null when it does not close on the line.</summary>
    private static ReadOnlyMemory<char>? ClosedObject(string line, int at)
    {
        int depth = 0;
        bool inString = false, escaped = false;
        for (int i = at; i < line.Length; i++)
        {
            char c = line[i];
            if (escaped) escaped = false;   // the character after a backslash in a string is passed over
            else if (inString)
            {
                if (c == '\\') escaped = true;
                else if (c == '"') inString = false;
            }
            else if (c == '"') inString = true;
            else if (c == '{') depth++;
            else if (c == '}' && --depth == 0) return line.AsMemory(at, i - at + 1);
        }
        return null;
    }

    private static DtekSchedule? ParseFact(string line)
    {
        if (AssignedObject(line) is not { } json) return null;
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { return null; }
        using (doc) return ScheduleOf(doc.RootElement, "site");
    }

    /// <summary>
    /// The <c>fact</c> object, the same on the site's page and in the dataset; null when it is not that shape. Bounded: at
    /// most 4 days, at most 24 queues a day, queue names of the distributor's form only, hours 1 to 24 only. Text that is
    /// no valid string (a lone surrogate) makes the whole answer unusable.
    /// </summary>
    private static DtekSchedule? ScheduleOf(JsonElement fact, string source)
    {
        try
        {
            if (fact.ValueKind != JsonValueKind.Object || !fact.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return null;
            string update = Clean(fact.TryGetProperty("update", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : "", MaxUpdateText);
            var schedule = new DtekSchedule { Update = update, UpdateAt = ParseDate(update, DtekTime.Kyiv), Source = source };
            foreach (var day in data.EnumerateObject())
            {
                if (schedule.Days.Count >= DtekTime.MaxDays) return null;
                if (FactDay(day) is not { } d) return null;
                schedule.Days.Add(d);
            }
            if (schedule.Days.Count == 0) return null;
            schedule.Days.Sort((a, b) => a.Start.CompareTo(b.Start));
            return schedule;
        }
        catch (InvalidOperationException) { return null; }   // a name or a value that is no valid text
    }

    /// <summary>One day of <c>fact.data</c>; null when its key, a queue name or an hour is out of bounds, or it has no queue.</summary>
    private static DtekDay? FactDay(JsonProperty day)
    {
        if (!long.TryParse(day.Name, NumberStyles.None, CultureInfo.InvariantCulture, out long start) || day.Value.ValueKind != JsonValueKind.Object) return null;
        var d = new DtekDay { Start = start };
        foreach (var queue in day.Value.EnumerateObject())
        {
            if (queue.Value.ValueKind != JsonValueKind.Object || d.Queues.Count >= MaxQueues || !IsQueue(queue.Name)) return null;
            if (!HoursSound(queue.Value)) return null;
            d.Queues[queue.Name] = Cells(queue.Value);
        }
        return d.Queues.Count == 0 ? null : d;
    }

    /// <summary>Every key of a queue's object is an hour from 1 to 24.</summary>
    private static bool HoursSound(JsonElement queue)
    {
        foreach (var hour in queue.EnumerateObject())
        {
            if (!int.TryParse(hour.Name, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n is < 1 or > 24) return false;
        }
        return true;
    }

    /// <summary>
    /// The public dataset: <c>fact</c> as on the site's page, and <c>lastUpdated</c> (ISO, UTC), the moment the dataset's
    /// own collector read the site, which is the schedule's collection time.
    /// </summary>
    public static DtekDatasetResult ParseDataset(string body, string? etag)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(body); }
        catch (JsonException) { return new(DtekStatus.Format, null, null, false, "the dataset is not JSON"); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                try { return Endpoint(root, out string why) is { } days ? new(DtekStatus.Ok, days, etag, false, "") : new(DtekStatus.Format, null, null, false, why); }
                catch (InvalidOperationException) { return new(DtekStatus.Format, null, null, false, "the answer carries text that is no valid string"); }
            }
            const string NoFact = "the dataset has no fact of the expected shape";
            if (root.ValueKind != JsonValueKind.Object) return new(DtekStatus.Format, null, null, false, NoFact);
            DateTimeOffset? collected = root.TryGetProperty("lastUpdated", out var at) && at.ValueKind == JsonValueKind.String && at.TryGetDateTimeOffset(out var read) ? read : null;
            // The announcement stands without a schedule: in an emergency the site may show none.
            bool? emergency = Emergency(root);
            if (!root.TryGetProperty("fact", out var fact) || ScheduleOf(fact, "dataset") is not { } schedule)
                return new(DtekStatus.Format, null, null, false, NoFact) { Emergency = emergency, AnnouncedAt = collected };
            if (collected is null) return new(DtekStatus.Format, null, null, false, "the dataset has no lastUpdated time");
            schedule.CollectedAt = collected.Value;
            return new(DtekStatus.Ok, schedule, etag, false, "") { Emergency = emergency };
        }
    }

    /// <summary>
    /// Emergency outages, the schedules not in force: the collector's own reading, <c>meta.emergency</c>, where it gives one
    /// (null = it cannot tell: a part of the region, an accident, notices that contradict), else the site's announcement,
    /// <c>attention.text</c>, naming both and not their end. Any other shape is no announcement and never fails the schedule.
    /// </summary>
    private static bool? Emergency(JsonElement root)
    {
        if (root.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("emergency", out var read))
        {
            if (read.ValueKind == JsonValueKind.Null) return null;
            if (read.ValueKind is JsonValueKind.True or JsonValueKind.False) return read.GetBoolean();
        }
        if (!root.TryGetProperty("attention", out var attention) || attention.ValueKind != JsonValueKind.Object
            || !attention.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String) return false;
        try
        {
            if (text.GetString() is not { } said) return false;
            bool Says(string words) => said.Contains(words, StringComparison.OrdinalIgnoreCase);
            return Says("екстрені відключення") && (Says("не діють") || Says("не діє")) && !Says("відключення скасован") && !Says("скасовано екстрені");
        }
        catch (InvalidOperationException) { return false; }   // text that is no valid string
    }

    /// <summary>
    /// Format B (design.md §11 rule 14): a root array of days <c>{ eventDate, queues: { "N.M": [{ from, to, status }] },
    /// createdAt, scheduleApprovedSince }</c>. Queue <c>N.M</c> is <c>GPVN.M</c>; a window with <c>status</c> 1 or none is
    /// planned off, another status is not an outage. The update time is the latest <c>scheduleApprovedSince</c>, else the
    /// latest <c>createdAt</c>; the collection time is the read's own (the service sets it). Anything out of bounds = null
    /// with the reason: nothing of such a body is taken in.
    /// </summary>
    private static DtekSchedule? Endpoint(JsonElement root, out string why)
    {
        var schedule = new DtekSchedule { Source = "endpoint" };
        var dates = new HashSet<DateTime>();
        (string Text, DateTimeOffset At)? approved = null, created = null;
        foreach (var day in root.EnumerateArray())
        {
            if (schedule.Days.Count >= DtekTime.MaxDays) { why = $"over {DtekTime.MaxDays} days"; return null; }
            if (EndpointDay(day, dates, out why) is not { } d) return null;
            schedule.Days.Add(d);
            approved = Latest(approved, day, "scheduleApprovedSince");
            created = Latest(created, day, "createdAt");
        }
        if (schedule.Days.Count == 0) { why = "no days"; return null; }
        if ((approved ?? created) is { } update) (schedule.Update, schedule.UpdateAt) = (update.Text, update.At);
        schedule.Days.Sort((a, b) => a.Start.CompareTo(b.Start));
        why = "";
        return schedule;
    }

    /// <summary>One day of format B: its date (new among <paramref name="dates"/>) and its queues; null with the reason when out of bounds.</summary>
    private static DtekDay? EndpointDay(JsonElement day, HashSet<DateTime> dates, out string why)
    {
        if (day.ValueKind != JsonValueKind.Object || !day.TryGetProperty("eventDate", out var ed) || ed.ValueKind != JsonValueKind.String
            || !DateTime.TryParseExact(ed.GetString(), "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        { why = "a day without an eventDate of the form DD.MM.YYYY"; return null; }
        // DtekTime.Resolve throws near DateTime's ends, and no day past 01.01.2100 is ever taken in
        if (new DateTimeOffset(date, TimeSpan.Zero).ToUnixTimeSeconds() is < 0 or >= DtekTime.MaxDayStart)
        { why = $"eventDate {Clean(ed.GetString(), MaxUpdateText)} out of range"; return null; }
        if (!dates.Add(date)) { why = $"eventDate {Clean(ed.GetString(), MaxUpdateText)} repeated"; return null; }
        if (!day.TryGetProperty("queues", out var queues) || queues.ValueKind != JsonValueKind.Object) { why = "a day without queues"; return null; }
        var d = new DtekDay { Start = DtekTime.Resolve(date, DtekTime.Kyiv, earlier: true).ToUnixTimeSeconds() };
        if (!EndpointQueues(queues, d, out why)) return null;
        if (d.Queues.Count == 0) { why = "a day without queues"; return null; }
        return d;
    }

    /// <summary>A day's queues of format B into <paramref name="d"/>; false with the reason at the first one out of bounds.</summary>
    private static bool EndpointQueues(JsonElement queues, DtekDay d, out string why)
    {
        why = "";
        foreach (var queue in queues.EnumerateObject())
        {
            string name = queue.Name.StartsWith("GPV", StringComparison.Ordinal) ? queue.Name : "GPV" + queue.Name;
            if (d.Queues.Count >= MaxQueues) { why = $"over {MaxQueues} queues"; return false; }
            if (!IsQueue(name)) { why = $"an unknown queue name {Clean(queue.Name, DtekSnapshot.MaxName)}"; return false; }
            if (d.Queues.ContainsKey(name)) { why = $"two queues named {name}"; return false; }
            if (OffCells(queue.Value, out why) is not { } cells) return false;
            d.Queues[name] = cells;
        }
        return true;
    }

    /// <summary>The later of <paramref name="best"/> and the day's <paramref name="key"/> read as Kyiv time; an unreadable value counts for nothing.</summary>
    private static (string, DateTimeOffset)? Latest((string Text, DateTimeOffset At)? best, JsonElement day, string key)
    {
        if (!day.TryGetProperty(key, out var v) || v.ValueKind != JsonValueKind.String) return best;
        string text = Clean(v.GetString(), MaxUpdateText);
        return ParseDate(text, DtekTime.Kyiv) is { } at && (best is null || at > best.Value.At) ? (text, at) : best;
    }

    /// <summary>A queue's windows as 24 cells: half hours on the grid, <c>to</c> after <c>from</c> (<c>00:00</c> = the day's end); null with the reason otherwise.</summary>
    private static string? OffCells(JsonElement windows, out string why)
    {
        if (windows.ValueKind != JsonValueKind.Array) { why = "a queue whose windows are no list"; return null; }
        var off = new bool[48];
        foreach (var w in windows.EnumerateArray())
        {
            if (!MarkWindow(w, off, out why)) return null;
        }
        why = "";
        return string.Create(24, off, static (span, o) =>
        {
            for (int n = 0; n < 24; n++) span[n] = (o[2 * n], o[2 * n + 1]) switch { (true, true) => '0', (true, false) => 'f', (false, true) => 's', _ => '1' };
        });
    }

    /// <summary>One window of a queue: its half hours marked off when it is planned off; false with the reason when it is out of bounds.</summary>
    private static bool MarkWindow(JsonElement w, bool[] off, out string why)
    {
        if (w.ValueKind != JsonValueKind.Object) { why = "a window that is no object"; return false; }
        int status = 1;
        if (w.TryGetProperty("status", out var s) && (s.ValueKind != JsonValueKind.Number || !s.TryGetInt32(out status))) { why = "a window whose status is no whole number"; return false; }
        if (HalfHour(w, "from") is not int from || HalfHour(w, "to") is not int to) { why = "a window whose from or to is not HH:MM on the half hour"; return false; }
        if (to == 0 && from > 0) to = 48;
        if (to <= from) { why = "a window whose to is not after its from"; return false; }
        why = "";
        if (status != 1) return true;
        for (int i = from; i < to; i++) off[i] = true;
        return true;
    }

    /// <summary>"HH:MM" on the half-hour grid as half hours since midnight; null when it is not.</summary>
    private static int? HalfHour(JsonElement w, string key) =>
        w.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
        && TimeOnly.TryParseExact(v.GetString(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) && t.Minute % 30 == 0
            ? t.Hour * 2 + t.Minute / 30 : null;

    /// <summary>24 characters, one per hour; an hour that is missing or not a known word is <c>?</c>.</summary>
    private static string Cells(JsonElement hours) => string.Create(24, hours, static (span, h) =>
    {
        for (int n = 1; n <= 24; n++)
        {
            span[n - 1] = h.TryGetProperty(n.ToString(CultureInfo.InvariantCulture), out var v) && v.ValueKind == JsonValueKind.String ? Code(v) : '?';
        }
    });

    /// <summary>The cell's code without building its string: a value that is no valid text is unknown like any other word.</summary>
    private static char Code(JsonElement cell) => Code(Array.Find(Words, w => cell.ValueEquals(w)));

    private static readonly string[] Words = ["yes", "no", "first", "second", "maybe", "mfirst", "msecond"];

    internal static char Code(string? word) => word switch
    {
        "yes" => '1',
        "no" => '0',
        "first" => 'f',
        "second" => 's',
        "maybe" => 'm',
        "mfirst" => 'a',
        "msecond" => 'b',
        _ => '?',
    };

    /// <summary>The two half hours of a cell.</summary>
    internal static (DtekSlot First, DtekSlot Second) Halves(char code) => code switch
    {
        '1' => (DtekSlot.On, DtekSlot.On),
        '0' => (DtekSlot.Off, DtekSlot.Off),
        'f' => (DtekSlot.Off, DtekSlot.On),
        's' => (DtekSlot.On, DtekSlot.Off),
        'm' => (DtekSlot.Possible, DtekSlot.Possible),
        'a' => (DtekSlot.Possible, DtekSlot.On),
        'b' => (DtekSlot.On, DtekSlot.Possible),
        _ => (DtekSlot.Unknown, DtekSlot.Unknown),
    };

    /// <summary>The address answer: the queues of <paramref name="house"/> and its current outage, if the site names one.</summary>
    public static DtekHouseResult ParseHouse(string body, string house)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(body); }
        catch (JsonException)
        {
            bool marker = BlockMarkers.Any(m => body.Contains(m, StringComparison.Ordinal));
            return new(marker ? DtekStatus.Blocked : DtekStatus.Format, null, marker ? "a challenge page instead of the address answer" : "the address answer is not JSON");
        }
        using (doc)
        {
            try { return HouseOf(doc.RootElement, house); }
            catch (InvalidOperationException) { return new(DtekStatus.Format, null, "the address answer carries text that is no valid string"); }
        }
    }

    /// <summary>Bounded: queue names of the distributor's form only, at most 24; the outage texts cleaned and cut to 120 characters.</summary>
    private static DtekHouseResult HouseOf(JsonElement root, string house)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("result", out var ok) || ok.ValueKind != JsonValueKind.True
            || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return new(DtekStatus.Format, null, "the address answer has no result/data");
        JsonElement? found = null;
        foreach (var h in data.EnumerateObject())
        {
            if (string.Equals(h.Name.Trim(), house.Trim(), StringComparison.OrdinalIgnoreCase)) { found = h.Value; break; }
        }
        if (found is not { ValueKind: JsonValueKind.Object } e) return new(DtekStatus.Format, null, "the configured house is not in the street's answer");
        var queues = SiteQueues(e);
        string Text(string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? Clean(v.GetString(), MaxSiteText) : "";
        string kind = Text("sub_type");
        return new(DtekStatus.Ok, new DtekHouse { Queues = [.. queues], Kind = kind.Length > 0 ? kind : Text("type"), StartText = Text("start_date"), EndText = Text("end_date") }, "");
    }

    /// <summary>The house's queues the site names: distributor-form names only, no repeats, at most 24.</summary>
    private static List<string> SiteQueues(JsonElement house)
    {
        var queues = new List<string>();
        if (!house.TryGetProperty("sub_type_reason", out var q) || q.ValueKind != JsonValueKind.Array) return queues;
        foreach (var item in q.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } name && IsQueue(name) && !queues.Contains(name) && queues.Count < MaxQueues) queues.Add(name);
        }
        return queues;
    }

    /// <summary>
    /// When the dataset's collector last checked <paramref name="region"/> and found it unchanged, from its STATUS.md: the
    /// table row <c>| [name](images/region/) | dd.MM.yyyy HH:mm:ss | ... | ✅ Без змін ... |</c>, Kyiv wall time. A check that
    /// published a change (<c>✅ Оновлено</c>) is null without a problem: the new dataset carries that time itself, and a
    /// cache may still answer the old one. Anything else is null with the reason.
    /// </summary>
    public static (DateTimeOffset? At, string Problem) ParseCheckedAt(string status, string region)
    {
        string link = $"](images/{region}/)";
        foreach (var line in status.EnumerateLines())
        {
            if (!line.Contains(link, StringComparison.Ordinal)) continue;
            string[] cells = line.ToString().Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (cells.Length < 3 || !cells[^1].StartsWith('✅')) return (null, $"the collector's last check of {region} failed");
            if (ParseDate(cells[1], DtekTime.Kyiv) is not { } at) return (null, $"the status row of {region} has no time");
            return (cells[^1].StartsWith("✅ Без змін", StringComparison.Ordinal) ? at : null, "");
        }
        return (null, $"the status has no row of {region}");
    }

    private static readonly string[] DateFormats =
    [
        "HH:mm dd.MM.yyyy", "H:mm dd.MM.yyyy", "dd.MM.yyyy HH:mm", "dd.MM.yyyy H:mm", "dd.MM.yyyy HH:mm:ss",
        "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm",
    ];

    /// <summary>A date of the site as Kyiv wall time; null when it is none of the known shapes (the raw text is shown then).</summary>
    public static DateTimeOffset? ParseDate(string text, TimeZoneInfo tz)
    {
        if (DateTimeOffset.TryParseExact(text, "yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact)) return exact;
        if (!DateTime.TryParseExact(text.Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var wall)) return null;
        return DtekTime.Resolve(wall, tz, earlier: true);
    }
}
