using BluettiWatcher.Io;
using static BluettiWatcher.Tests.Fx;

namespace BluettiWatcher.Tests;

/// <summary>The spaced outward ask of the setup card (the scan, the cloud's device list), on an ask the test answers by hand.</summary>
public sealed class SpacedAskTests
{
    [Fact]
    public async Task An_answer_that_comes_after_Forget_is_not_kept_and_the_next_ask_runs_anew()
    {
        var ct = TestContext.Current.CancellationToken;
        var ask = new SpacedAsk<string>(new ManualClock(T0));
        var first = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int runs = 0;

        // The old account's list is on its way when a sign-in forgets what was asked.
        var old = ask.AskAsync(() => { runs++; return first.Task; }, ct);
        ask.Forget();
        first.SetResult("old account");
        Assert.Equal("old account", await old);
        Assert.False(ask.TryLast(out _));

        // Within the spacing: the next ask runs, it does not get the old answer.
        Assert.Equal("new account", await ask.AskAsync(() => { runs++; return Task.FromResult("new account"); }, ct));
        Assert.Equal(2, runs);
        Assert.True(ask.TryLast(out string? last));
        Assert.Equal("new account", last);
    }

    [Fact]
    public async Task A_failed_answer_is_not_given_again_and_the_next_ask_runs_at_once()
    {
        var ct = TestContext.Current.CancellationToken;
        var ask = new SpacedAsk<string>(new ManualClock(T0), a => string.Equals(a, "failed", StringComparison.Ordinal));
        int runs = 0;

        Assert.Equal("failed", await ask.AskAsync(() => { runs++; return Task.FromResult("failed"); }, ct));
        Assert.False(ask.TryLast(out _));

        // Try again within the spacing: a new ask, whose good answer is then spaced as before.
        Assert.Equal("found", await ask.AskAsync(() => { runs++; return Task.FromResult("found"); }, ct));
        Assert.Equal("found", await ask.AskAsync(() => { runs++; return Task.FromResult("asked again"); }, ct));
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task Asks_made_while_an_ask_that_fails_runs_join_it()
    {
        var ct = TestContext.Current.CancellationToken;
        var ask = new SpacedAsk<string>(new ManualClock(T0), a => string.Equals(a, "failed", StringComparison.Ordinal));
        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int runs = 0;

        var first = ask.AskAsync(() => { runs++; return answer.Task; }, ct);
        var second = ask.AskAsync(() => { runs++; return Task.FromResult("second ask"); }, ct);
        answer.SetResult("failed");

        Assert.Equal(["failed", "failed"], await Task.WhenAll(first, second));
        Assert.Equal(1, runs);
    }
}
