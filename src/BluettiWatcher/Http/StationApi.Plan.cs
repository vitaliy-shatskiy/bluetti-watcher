using System.Text.Json;
using BluettiWatcher.PowerMode;

namespace BluettiWatcher.Http;

internal sealed partial class StationApi
{
    /// <summary>The longest /api/now?settle=1 waits for a page choice to settle; with <see cref="PlanWait"/> under the server's 10 s.</summary>
    internal static readonly TimeSpan SettleWait = TimeSpan.FromSeconds(7);

    /// <summary>The longest a request waits for a fresh read of the active plan; past it the last one known answers.</summary>
    internal static readonly TimeSpan PlanWait = TimeSpan.FromSeconds(2);

    /// <summary>Kept free at the end of a request to write its answer.</summary>
    internal static readonly TimeSpan AnswerReserve = TimeSpan.FromSeconds(1);

    /// <summary>What is left of the server's request limit, less the answer's reserve (real time: the limit is).</summary>
    private static TimeSpan Left(HttpRequest r) =>
        MiniHttpServer.RequestLimit - System.Diagnostics.Stopwatch.GetElapsedTime(r.StartedAt) - AnswerReserve;

    /// <summary>The wait, at most <paramref name="left"/>, never under zero.</summary>
    private static TimeSpan Bounded(TimeSpan wait, TimeSpan left)
    {
        if (left <= TimeSpan.Zero) return TimeSpan.Zero;
        return wait < left ? wait : left;
    }

    private readonly Lock _planGate = new();
    private (string Id, string Name) _plan = ("", "");
    private long _planEpoch = -1;
    private long _planWrites;
    private Task<(string, string)>? _planRead;

    /// <summary>
    /// The active Windows plan for the page: id high | balanced | saver | other ("" = unknown) and its name. Read again only
    /// after a poll, an applied page choice, a pass of the modes engine or a plan write moved the epoch; one read at a time, off the request thread
    /// (powercfg could hang), waited for at most <paramref name="wait"/> (<see cref="PlanWait"/> or less).
    /// </summary>
    private async Task<(string Id, string Name)> ActivePlanAsync(TimeSpan wait, CancellationToken ct)
    {
        if (activePlan is null) return ("", "");
        long epoch = service.PlanEpoch + (modes?.PlanEpoch ?? 0) + Interlocked.Read(ref _planWrites);
        Task<(string, string)>? read;
        lock (_planGate)
        {
            if (epoch == _planEpoch && _planRead is null) return _plan;
            if (_planRead is null)
            {
                _planEpoch = epoch;
                // A blocking process call kept off the request: the request waits for it only up to PlanWait.
                _planRead = Task.Run(activePlan, CancellationToken.None);
            }
            read = _planRead;
        }
        try
        {
            var (guid, name) = await read.WaitAsync(wait, ct);
            lock (_planGate)
            {
                _plan = (PlanId(guid), name);
                if (ReferenceEquals(_planRead, read)) _planRead = null;
                return _plan;
            }
        }
        catch (TimeoutException) { lock (_planGate) return _plan; }
        // Any failure but the request's own cancellation drops the read: a faulted read kept would fail every later request.
        catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested))
        {
            Once("plan read", e);
            lock (_planGate)
            {
                if (ReferenceEquals(_planRead, read)) _planRead = null;
                return _plan;
            }
        }
    }

    private static string PlanId(string guid) => guid switch
        {
            "" => "",
            PowerModeSwitch.HighPlan => "high",
            PowerModeSwitch.BalancedPlan => "balanced",
            PowerModeSwitch.SaverPlan => "saver",
            _ => "other",
        };

    /// <summary>The plan the end of eco sets (power-mode.config.json beside the flag); the switch reads the file as before.</summary>
    private HttpResponse SetReturnPlan(HttpRequest r)
    {
        string? plan;
        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            plan = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(ReturnPlanKey, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (JsonException) { return HttpResponse.Text(400, "body must be JSON { \"returnPlan\": \"high\" | \"balanced\" | \"previous\" }"); }
        if (plan is null || !ReturnPlanFile.IsChoice(plan)) return HttpResponse.Text(400, "returnPlan must be high, balanced or previous");
        var (status, error) = ReturnPlanFile.Write(config.FlagFile, plan);
        Interlocked.Increment(ref _planWrites);
        if (status == 0) log?.Invoke($"page: after eco = {plan}");
        else log?.Invoke($"page: after eco = {plan} not saved: {error}");
        return HttpResponse.Json(status == 0 ? 200 : status, Write(w =>
        {
            w.WriteStartObject();
            w.WriteBoolean("ok", status == 0);
            w.WriteString(ReturnPlanKey, ReturnPlanFile.Read(config.FlagFile));
            w.WriteString("message", error);
            w.WriteEndObject();
        }));
    }
}
