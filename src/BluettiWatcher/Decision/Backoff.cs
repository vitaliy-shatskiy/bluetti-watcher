namespace BluettiWatcher.Decision;

/// <summary>
/// A failing action backs off: the next try 1, 2, 4, 8 minutes after a failure, then every 10 minutes; a success resets
/// it. One per action kind; never a retry loop at the poll rate.
/// </summary>
internal sealed class Backoff
{
    private static readonly int[] DelaysSec = [60, 120, 240, 480, 600];
    private readonly Dictionary<string, (int Failures, DateTimeOffset NextAt)> _keys = new(StringComparer.Ordinal);

    public static TimeSpan Delay(int failures) => TimeSpan.FromSeconds(DelaysSec[Math.Clamp(failures, 1, DelaysSec.Length) - 1]);

    /// <summary>true = the action may run now.</summary>
    public bool Open(string key, DateTimeOffset now) => !_keys.TryGetValue(key, out var k) || now >= k.NextAt;

    /// <summary>Records a failure; returns the time of the next try.</summary>
    public DateTimeOffset Failed(string key, DateTimeOffset now)
    {
        int failures = _keys.TryGetValue(key, out var k) ? k.Failures + 1 : 1;
        var next = now + Delay(failures);
        _keys[key] = (failures, next);
        return next;
    }

    public void Succeeded(string key) => _keys.Remove(key);

    /// <summary>When a key that failed may run again; null = it may now (never failed or succeeded since).</summary>
    public DateTimeOffset? NextAt(string key) => _keys.TryGetValue(key, out var k) ? k.NextAt : null;
}
