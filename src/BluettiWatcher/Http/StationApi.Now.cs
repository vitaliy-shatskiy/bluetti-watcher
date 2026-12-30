using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BluettiWatcher.Decision;
using BluettiWatcher.DtekWatcher;
using BluettiWatcher.Io;
using BluettiWatcher.PowerMode;

namespace BluettiWatcher.Http;

internal sealed partial class StationApi
{
    /// <summary>
    /// The library's output mode for the page: BYPASS_OUTPUT_D -> "bypass output (D)". The C / D suffix is the library's
    /// own enum name (bluetti_bt_lib enums/output_mode.py), a variant letter, not a cut word.
    /// </summary>
    internal static string ModeLabel(string? mode)
    {
        if (string.IsNullOrEmpty(mode)) return "";
        var words = mode.Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 1 && words[^1].Length == 1) return string.Join(' ', words[..^1]).ToLowerInvariant() + $" ({words[^1]})";
        return string.Join(' ', words).ToLowerInvariant();
    }

    /// <summary>
    /// The rejected-reading note, coded so the page translates its reason: <see cref="StationDecision.Check"/>'s two forms
    /// get their own codes, the missing fields as value codes or the numbers as args. Any other reason keeps the plain code
    /// with the English reason as its arg.
    /// </summary>
    internal static PageNote RejectedNote(string clock, string why)
    {
        string text = $"reading rejected at {clock}: {why}";
        var incomplete = IncompleteReason().Match(why);
        if (incomplete.Success)
        {
            var fields = incomplete.Groups["fields"].Value.Split(", ").Select(f => f switch
            {
                "SOC" => "soc", "AC input power" => "ac-input-power", "AC output power" => "ac-output-power", "output mode" => "output-mode", _ => null,
            }).ToList();
            if (fields.TrueForAll(f => f is not null)) return new(PageCodes.ReadingRejectedIncomplete, text, clock, string.Join(", ", fields));
        }
        var implausible = ImplausibleReason().Match(why);
        if (implausible.Success)
            return new(PageCodes.ReadingRejectedImplausible, text, clock, implausible.Groups["soc"].Value, implausible.Groups["before"].Value, implausible.Groups["seconds"].Value);
        return new(PageCodes.ReadingRejected, text, clock, why);
    }

    [GeneratedRegex(@"^incomplete \(no valid (?<fields>.+)\)$", RegexOptions.None, RegexTimeout.MatchTimeoutMs)]
    private static partial Regex IncompleteReason();

    [GeneratedRegex(@"^implausible \((?<soc>[0-9.]+) % after (?<before>[0-9.]+) % (?<seconds>-?[0-9]+) s earlier\)$", RegexOptions.None, RegexTimeout.MatchTimeoutMs)]
    private static partial Regex ImplausibleReason();

    private byte[] Now(DateTimeOffset now, (string Id, string Name) plan)
    {
        var s = service.State;
        var last = service.LastAccepted;
        var lastAt = service.LastAcceptedAt;
        var flag = service.LastFlag;
        var notes = StateNotes(s, flag, now);
        var wake = service.Wake;
        if (wake is { Error.Length: > 0 }) notes.Add(new(PageCodes.WakeDisarmFailed, $"the wake timer could not be turned off ({wake.Error}): retrying", wake.Error));
        var runtime = Runtime(last, now);
        var schedule = dtek?.View(s.Cut, runtime.HoursLeft, runtime.HoursToHibernate, last?.Soc) ?? DtekView.Off();
        return Write(w =>
        {
            w.WriteStartObject();
            w.WriteString("type", config.Station.Model);
            if (config.EffectiveCapacityWh is { } capWh) w.WriteNumber("capacityWh", capWh); else w.WriteNull("capacityWh");
            w.WriteNumber("efficiency", config.Efficiency);
            w.WriteString("mode", ModeLabel(last?.Mode));
            w.WriteString("eco", FlagFileReader.EcoText(flag, now, time.LocalTimeZone));
            Note(w, "ecoNote", FlagFileReader.EcoNote(flag, now, time.LocalTimeZone));
            w.WriteString("modeCode", last?.Mode ?? "");
            w.WriteString("manual", s.Manual.ToString().ToLowerInvariant());
            if (s.ModePending is { } pending) w.WriteString(ModePendingKey, pending.ToString().ToLowerInvariant()); else w.WriteNull(ModePendingKey);
            w.WriteString("modeError", service.ModeError);
            w.WriteString(ReturnPlanKey, ReturnPlanFile.Read(config.FlagFile));
            Note(w, "modeErrorNote", ModeErrorNote(service.ModeError));
            Note(w, "modeHold", ModeHold(s, service.AutoAwaitsReading));
            w.WriteString("powerMode", (flag?.View ?? FlagView.Unreadable).Mode);
            w.WriteStartObject("powerPlan");
            w.WriteString("id", plan.Id);
            w.WriteString("name", plan.Name);
            w.WriteEndObject();
            w.WriteString("level", s.Level.ToString().ToLowerInvariant());
            w.WriteBoolean("cut", s.Cut);
            Time(w, "hibernateDelayedUntil", s.Cut ? s.HibernateDelayedUntil : null);
            Time(w, "ecoAt", StationDecision.EcoAt(s, flag?.View ?? FlagView.Unreadable, now, config));
            w.WriteString("grid", s.Grid.ToString().ToLowerInvariant());
            w.WriteBoolean("silent", s.Silent);
            w.WriteString("note", string.Join(" · ", notes.Select(n => n.Text)));
            Notes(w, "notes", notes);
            w.WriteBoolean("dryRun", config.DryRun);
            Num(w, "hoursLeft", runtime.HoursLeft);
            if (runtime.Source is { } src) w.WriteString("runtimeSource", src); else w.WriteNull("runtimeSource");
            Num(w, "ratePerHour", runtime.RatePerHour);
            Num(w, "hoursLeftLow", runtime.HoursLeftLow);
            Num(w, "hoursLeftHigh", runtime.HoursLeftHigh);
            Num(w, "learnedEfficiency", Learned(), 3);
            w.WriteStartObject("thresholds");
            w.WriteNumber("emergencyAt", config.EmergencyAt);
            w.WriteNumber("stopAt", config.StopAt);
            w.WriteNumber("warnAt", config.WarnAt);
            w.WriteNumber("hibernateAt", config.HibernateAt);
            w.WriteEndObject();
            var th = service.Thresholds;
            w.WriteStartObject("effectiveThresholds");
            w.WriteNumber("emergencyAt", th.EmergencyAt);
            w.WriteNumber("stopAt", th.StopAt);
            w.WriteNumber("warnAt", th.WarnAt);
            w.WriteNumber("hibernateAt", th.HibernateAt);
            Num(w, "drainPerHour", th.DrainPerHour);
            w.WriteEndObject();
            WriteLast(w, last, lastAt, runtime.HoursLeft);
            WriteWake(w, wake);
            w.WriteStartObject("dtekWatcher");
            WriteDtek(w, schedule);
            w.WriteEndObject();
            w.WriteEndObject();
        });
    }

    /// <summary>The notes the station's state raises, the most urgent first; the wake note is added after them.</summary>
    private List<PageNote> StateNotes(StationState s, PowerModeFlag? flag, DateTimeOffset now)
    {
        var notes = new List<PageNote>();
        if (s.Silent && s.SilentSince is { } ss) notes.Add(new(PageCodes.StationSilent, $"station silent since {Clock(ss)}", Clock(ss)));
        if (s.HibernateDelayedUntil is { } hd && s.Cut)
        {
            string until = Clock(hd), moved = s.RebasedAt is { } rb ? Clock(rb) : "?", level = config.HibernateAt.ToString("0.##", CultureInfo.InvariantCulture);
            notes.Insert(0, new(PageCodes.HibernateHeld, $"hibernate held back until {until}: the baseline moved at {moved}, the battery must stay at or under {level} %", until, moved, level));
        }
        if (s.Manual == ManualMode.Max && service.EmergencyHolds(flag)) notes.Insert(0, new(PageCodes.MaxHeld, StationService.MaxHeldBack));
        // Shown only while the newest reading is the rejected one: an accepted reading after it ends the note (the log keeps it).
        if (s.Rejected.Length > 0 && s.RejectedAt is { } ra && (now - ra).TotalHours < 6 && !(s.LastAt is { } la && la > ra))
            notes.Add(RejectedNote(Clock(ra), s.Rejected));
        return notes;
    }

    /// <summary>"last": the last accepted reading with its time, null when there is none.</summary>
    private static void WriteLast(Utf8JsonWriter w, Reading? last, DateTimeOffset? lastAt, double? hoursLeft)
    {
        if (last is null || lastAt is not { } at) { w.WriteNull("last"); return; }
        w.WriteStartObject("last");
        w.WriteString("at", Iso(at));
        Num(w, "soc", last.Soc);
        Num(w, "inAc", last.InAc);
        Num(w, "inDc", last.InDc);
        Num(w, "outAc", last.OutAc);
        Num(w, "outDc", last.OutDc);
        Num(w, "volt", last.Volt);
        Num(w, "hz", last.Hz, 2);
        Num(w, "gridVolt", last.GridVolt);
        Num(w, "gridHz", last.GridHz);
        w.WriteBoolean("mains", last.InAc > 0);
        WriteStationExtras(w, last.Extras, hoursLeft);
        w.WriteEndObject();
    }

    /// <summary>"wake": the wake timer's state, null when no wake timer is wired.</summary>
    private static void WriteWake(Utf8JsonWriter w, WakeStatus? wake)
    {
        if (wake is null) { w.WriteNull("wake"); return; }
        w.WriteStartObject("wake");
        w.WriteNumber("everyMinutes", wake.EveryMinutes);
        w.WriteNumber("floorPercent", wake.FloorPercent);
        w.WriteBoolean("armed", wake.Armed);
        Time(w, "wakeAt", wake.WakeAt);
        w.WriteBoolean("disarmOwed", wake.Owed);
        w.WriteString("error", wake.Error);
        w.WriteEndObject();
    }

    internal static void Note(Utf8JsonWriter w, string name, PageNote? n)
    {
        if (n is null) { w.WriteNull(name); return; }
        w.WriteStartObject(name);
        NoteBody(w, n);
        w.WriteEndObject();
    }

    private static void NoteBody(Utf8JsonWriter w, PageNote n)
    {
        w.WriteString("code", n.Code);
        w.WriteString("text", n.Text);
        w.WriteStartArray("args");
        foreach (var a in n.Args) w.WriteStringValue(a);
        w.WriteEndArray();
    }

    private static void Notes(Utf8JsonWriter w, string name, IEnumerable<PageNote> notes)
    {
        w.WriteStartArray(name);
        foreach (var n in notes) { w.WriteStartObject(); NoteBody(w, n); w.WriteEndObject(); }
        w.WriteEndArray();
    }

    /// <summary>
    /// What holds the mode, for the line under the buttons: a manual choice lasts until the next observed mains change or
    /// Auto (design.md §5); an Auto after one waits for the next reading's decision. null = the battery rules decide.
    /// </summary>
    internal static PageNote? ModeHold(StationState s, bool autoAwaitsReading) => s.Manual switch
    {
        ManualMode.Max when s.Cut => new(PageCodes.MaxPinnedCut, "Max pinned until mains returns or you press Auto"),
        ManualMode.Max => new(PageCodes.MaxPinnedMains, "Max pinned until mains goes out or you press Auto"),
        ManualMode.Eco when s.Cut => new(PageCodes.EcoPinnedCut, "Eco pinned until mains returns or you press Auto"),
        ManualMode.Eco => new(PageCodes.EcoPinnedMains, "Eco pinned until mains goes out or you press Auto"),
        _ when autoAwaitsReading => new(PageCodes.AutoNext, "Auto: the battery rules decide at the next reading, taken now"),
        _ => null,
    };

    /// <summary>The saved mode refusal or failure as a coded note; "" = none. The text is the service's; the code is read from its known shapes.</summary>
    internal static PageNote? ModeErrorNote(string error)
    {
        if (error.Length == 0) return null;
        if (string.Equals(error, StationService.MaxHeldBack, StringComparison.Ordinal)) return new(PageCodes.MaxHeld, error);
        if (string.Equals(error, StationService.EcoHeldBack, StringComparison.Ordinal)) return new(PageCodes.EcoHeld, error);
        if (string.Equals(error, StationService.AutoLiftHeldBack, StringComparison.Ordinal)) return new(PageCodes.AutoHeld, error);
        int colon = error.IndexOf(": ", StringComparison.Ordinal);
        string head = colon > 0 ? error[..colon] : "";
        string rest = colon > 0 ? error[(colon + 2)..] : "";
        if (head.EndsWith(" dropped", StringComparison.Ordinal) && Enum.TryParse<ManualMode>(head[..^" dropped".Length], out var dropped))
        {
            string mode = dropped.ToString();
            return rest switch
            {
                "mains came back before it ran" => new(PageCodes.ModeDroppedBack, error, mode),
                "mains was lost before it ran" => new(PageCodes.ModeDroppedLost, error, mode),
                _ => new(PageCodes.ModeDropped, error, mode, rest),
            };
        }
        if (Enum.TryParse<ManualMode>(head, out var failed) && string.Equals(head, failed.ToString(), StringComparison.Ordinal))
            return string.Equals(rest, StationService.FlagUnreadable, StringComparison.Ordinal) ? new(PageCodes.FlagUnreadable, error, head) : new(PageCodes.ModeFailed, error, head, rest);
        return new(PageCodes.ModeOther, error, error);
    }

    /// <summary>The DTEK Watcher module's object in /api/now (design.md §11 rule 14).</summary>
    private static void WriteDtek(Utf8JsonWriter w, DtekView v)
    {
        w.WriteString(StateKey, v.State);
        w.WriteString("note", v.Note);
        Notes(w, "notes", v.Notes);
        w.WriteString("source", v.Source);
        w.WriteString("update", v.Update);
        Time(w, "collectedAt", v.CollectedAt);
        Time(w, "checkedAt", v.CheckedAt);
        if (v.Emergency is { } emergency) w.WriteBoolean("emergency", emergency); else w.WriteNull("emergency");
        w.WriteString("siteUrl", v.SiteUrl);
        w.WriteString("datasetState", v.DatasetState);
        w.WriteString("siteState", v.SiteState);
        w.WriteStartArray("queues");
        foreach (var q in v.Queues) w.WriteStringValue(q);
        w.WriteEndArray();
        w.WriteString("queuesSource", v.QueuesSource);
        w.WriteString("queue", v.Queue);
        w.WriteString("queueSource", v.QueueSource);
        w.WriteString("queueOrigin", v.QueueOrigin);
        w.WriteNumber("queueContradictions", v.QueueContradictions);
        Strings(w, "queueSet", v.QueueSet);
        Time(w, "nextStart", v.NextStart);
        Time(w, "nextEnd", v.NextEnd);
        w.WriteString("nextQueue", v.NextQueue);
        Strings(w, "nextQueues", v.NextQueues);
        Time(w, "return", v.Return);
        w.WriteString("outageKind", v.OutageKind);
        w.WriteString("outageStart", v.OutageStart);
        w.WriteString("outageEnd", v.OutageEnd);
        Time(w, "outageEndAt", v.OutageEndAt);
        w.WriteString("batteryLasts", v.BatteryLasts);
        if (v.SocAtReturn is { } atReturn) w.WriteNumber("socAtReturn", atReturn); else w.WriteNull("socAtReturn");
        w.WriteStartArray("planned");
        foreach (var i in v.Planned)
        {
            w.WriteStartObject();
            Time(w, "start", i.Start);
            Time(w, "end", i.End);
            Strings(w, "queues", i.Queues);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteBoolean("overdue", v.Overdue);
        if (v.OverdueMin is { } late) w.WriteNumber("overdueMin", late); else w.WriteNull("overdueMin");
        Time(w, "plannedReturn", v.PlannedReturn);
        Time(w, "batteryUntil", v.BatteryUntil);
        w.WriteNumber("planChanges", v.PlanChanges);
        if (v.LateBackMin is { } usual) w.WriteNumber("lateBackMin", usual); else w.WriteNull("lateBackMin");
        w.WriteNumber("lateCuts", v.LateCuts);
        w.WriteString("today", v.Today);
        w.WriteString("tomorrow", v.Tomorrow);
        w.WriteStartArray("windows");
        foreach (var d in v.Windows)
        {
            w.WriteStartObject();
            w.WriteString("queue", d.Queue);
            w.WriteString("today", d.Today);
            w.WriteString("tomorrow", d.Tomorrow);
            w.WriteStartArray("intervals");
            foreach (var i in d.Intervals)
            {
                w.WriteStartObject();
                Time(w, "start", i.Start);
                Time(w, "end", i.End);
                Strings(w, "queues", i.Queues);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>The station's own extras of the last reading (V2 stations); the station's time to empty beside the watcher's.</summary>
    private static void WriteStationExtras(Utf8JsonWriter w, StationExtras? x, double? hoursLeft)
    {
        if (x is null) { w.WriteNull("station"); return; }
        w.WriteStartObject("station");
        Num(w, "packVolt", x.PackVolt);
        Num(w, "packAmp", x.PackAmp);
        Num(w, "minutesToFull", x.StationMinutesToFull, 0);
        Num(w, "minutesToEmpty", x.StationMinutesToEmpty, 0);
        // Station minus watcher, hours: positive = the station expects longer than the watcher's estimate.
        Num(w, "emptyGapHours", x.StationMinutesToEmpty is { } m && hoursLeft is { } h ? m / 60.0 - h : null, 2);
        if (x.Warnings is { } warnings) Strings(w, "warnings", warnings); else w.WriteNull("warnings");
        if (x.Faults is { } faults) Strings(w, "faults", faults); else w.WriteNull("faults");
        Num(w, "tempAmbient", x.TempAmbient, 0);
        Num(w, "tempInverter", x.TempInverter, 0);
        Num(w, "tempPvDcDc", x.TempPvDcDc, 0);
        w.WriteEndObject();
    }
}
