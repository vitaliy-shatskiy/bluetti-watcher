using System.Net;
using System.Net.Sockets;
using BluettiWatcher.Http;

namespace BluettiWatcher.Tests;

/// <summary>The drain before a stop waits for the requests being answered, never for a connection that has sent none.</summary>
public sealed class MiniHttpDrainTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task DrainAsync_IdleConnectionOnly_EndsAtOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        using var server = new MiniHttpServer(IPAddress.Loopback, 0, (_, _) => Task.FromResult(HttpResponse.Text(200, "ok")), _ => { });
        server.Start();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var serving = server.RunAsync(stop.Token);
        using var idle = new TcpClient();
        await idle.ConnectAsync(IPAddress.Loopback, server.BoundPort, ct);
        // accepted in order: an answer to a later connection means the idle one is accepted and holds its slot
        using var client = new HttpClient { Timeout = Guard };
        Assert.StartsWith("ok", await client.GetStringAsync(new Uri($"http://127.0.0.1:{server.BoundPort}/"), ct), StringComparison.Ordinal);

        Assert.True(await server.DrainAsync(Guard).WaitAsync(TimeSpan.FromSeconds(2), ct));   // the head timeout, 5 s, is not waited for

        await stop.CancelAsync();
        await serving;
    }

    [Fact]
    public async Task DrainAsync_AnswerBeingMade_WaitsForItAndSaysWhenItIsNotSent()
    {
        var ct = TestContext.Current.CancellationToken;
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = new MiniHttpServer(IPAddress.Loopback, 0, async (_, _) =>
        {
            reached.SetResult();
            await go.Task;
            return HttpResponse.Text(200, "ok");
        }, _ => { });
        server.Start();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var serving = server.RunAsync(stop.Token);
        using var client = new HttpClient { Timeout = Guard };
        var answer = client.GetStringAsync(new Uri($"http://127.0.0.1:{server.BoundPort}/"), ct);
        await reached.Task.WaitAsync(Guard, ct);

        Assert.False(await server.DrainAsync(TimeSpan.Zero));
        var drain = server.DrainAsync(Guard);
        Assert.False(drain.IsCompleted);
        go.SetResult();
        Assert.True(await drain.WaitAsync(Guard, ct));
        Assert.StartsWith("ok", await answer, StringComparison.Ordinal);

        await stop.CancelAsync();
        await serving;
    }
}
