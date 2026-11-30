using System.Text.Json;

namespace BluettiWatcher.Http;

internal sealed partial class StationApi
{
    /// <summary>The health's sources state: off (every source switched off), setup (nothing can poll, nothing switched off) or on.</summary>
    private string SourcesState()
    {
        if (config.SourcesOff) return "off";
        return config.PollProblem is not null || service.NeedsSetup?.Invoke() == true ? "setup" : "on";
    }

    private byte[] Health(DateTimeOffset now)
    {
        var s = service.State;
        var (raw, agg) = store.Counts();
        return Write(w =>
        {
            w.WriteStartObject();
            string? problem = config.ConfigProblem;
            w.WriteBoolean("ok", problem is null);
            if (problem is not null) w.WriteString(ProblemKey, problem); else w.WriteNull(ProblemKey);
            w.WriteString("version", typeof(StationApi).Assembly.GetName().Version?.ToString() ?? "");
            w.WriteNumber("uptimeSec", (long)(now - startedAt).TotalSeconds);
            w.WriteBoolean("dryRun", config.DryRun);
            Time(w, "lastPollAt", service.LastPollAt);
            Time(w, "lastAcceptedAt", service.LastAcceptedAt);
            if (service.LastAccepted?.Source is { } src) w.WriteString("lastSource", src); else w.WriteNull("lastSource");
            // Information, not a problem: an encrypted station is read through the cloud fallback (ok stays as it is).
            w.WriteBoolean("bluetoothEncrypted", bluetoothEncrypted?.Invoke() ?? false);
            // Also information: a Bluetooth read abandoned at its hard bound is still alive (until it ends or is given up).
            w.WriteBoolean("bluetoothStalled", bluetoothStalled?.Invoke() ?? false);
            w.WriteString("readingSource", config.SourceName);
            // on · off (every source switched off: no station, no alarm) · setup (nothing can poll, nothing switched off).
            w.WriteString("sources", SourcesState());
            CloudState(w);
            w.WriteNumber("misses", config.SourcesOff ? 0 : s.Misses);
            w.WriteBoolean("silent", !config.SourcesOff && s.Silent);
            w.WriteNumber("rawRows", raw);
            w.WriteNumber("aggregateRows", agg);
            // The station's optional register blocks (V2 stations) and whether it serves them: the live check after an install.
            w.WriteStartObject("stationBlocks");
            foreach (var (name, support) in stationBlocks?.Invoke() ?? []) w.WriteString(name, support);
            w.WriteEndObject();
            if (broker?.Invoke() is { } b) WriteBroker(w, b);
            w.WriteEndObject();
        });
    }

    /// <summary>The power modes' admin broker: missing, stale (older than this service: its elevated refresh is due) or current.</summary>
    private static void WriteBroker(Utf8JsonWriter w, Modes.Broker.BrokerStatus b)
    {
        w.WriteStartObject("broker");
        w.WriteString(StateKey, b.State);
        if (b.Version is { } bv) w.WriteString("version", bv); else w.WriteNull("version");
        if (b.Problem is { } bp) w.WriteString(ProblemKey, bp); else w.WriteNull(ProblemKey);
        w.WriteEndObject();
    }
}
