using System.Diagnostics.CodeAnalysis;

namespace BluettiWatcher.Io;

/// <summary>
/// An outward ask the page may press often (the setup scan, the cloud's device list): one runs at a time, asks while it
/// runs join it, asks within <see cref="Spacing"/> of the last answer get that answer, unless <paramref name="failed"/> calls
/// it a failure. The ask runs on no request's token: a request that goes away leaves it to answer the others.
/// </summary>
internal sealed class SpacedAsk<T>(TimeProvider time, Func<T, bool>? failed = null)
{
    /// <summary>At most one outward ask per this much time after one that answered, whatever the page presses.</summary>
    private static TimeSpan Spacing => TimeSpan.FromSeconds(15);

    private readonly Lock _lock = new();
    private Task<T>? _running;
    private (T Answer, DateTimeOffset At)? _last;
    private long _epoch;   // raised by Forget: an ask begun before it neither records its answer nor is joined after it

    /// <summary>The last answer; false before one came or after <see cref="Forget"/>.</summary>
    public bool TryLast([MaybeNullWhen(false)] out T answer)
    {
        lock (_lock)
        {
            if (_last is { } last)
            {
                answer = last.Answer;
                return true;
            }
            answer = default;
            return false;
        }
    }

    /// <summary>What the last ask answered, or the one running now will answer, no longer applies: the next ask runs whatever the spacing.</summary>
    public void Forget()
    {
        lock (_lock)
        {
            _last = null;
            _running = null;
            _epoch++;
        }
    }

    /// <summary>The last answer while it is younger than the spacing, else the running ask, else a new one. <paramref name="run"/> must not throw.</summary>
    public Task<T> AskAsync(Func<Task<T>> run, CancellationToken ct) => StartOrJoinAsync(run, null, default!, ct);   // refused is read only with a mayStart

    /// <summary>As <see cref="AskAsync(Func{Task{T}}, CancellationToken)"/>; a new ask that <paramref name="mayStart"/> refuses answers <paramref name="refused"/> at once and records nothing.</summary>
    public Task<T> AskAsync(Func<Task<T>> run, Func<bool> mayStart, T refused, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mayStart);
        return StartOrJoinAsync(run, mayStart, refused, ct);
    }

    private Task<T> StartOrJoinAsync(Func<Task<T>> run, Func<bool>? mayStart, T refused, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        Task<T> ask;
        lock (_lock)
        {
            if (_running is null)
            {
                if (_last is { } last && time.GetUtcNow() - last.At is var age && age < Spacing && age >= TimeSpan.Zero) return Task.FromResult(last.Answer);
                if (mayStart is not null && !mayStart()) return Task.FromResult(refused);
                _running = RunAsync(run, _epoch);
            }
            ask = _running;
        }
        return ask.WaitAsync(ct);
    }

    private async Task<T> RunAsync(Func<Task<T>> run, long epoch)
    {
        await Task.Yield();   // leaves the caller's lock before the ask starts
        try
        {
            T answer = await run();
            lock (_lock)
            {
                // A failed answer is never given again: "Try again" must ask anew, not meet the failure for the spacing.
                if (epoch == _epoch) _last = failed?.Invoke(answer) == true ? null : (answer, time.GetUtcNow());
            }
            return answer;
        }
        finally
        {
            lock (_lock)
            {
                if (epoch == _epoch) _running = null;
            }
        }
    }
}
