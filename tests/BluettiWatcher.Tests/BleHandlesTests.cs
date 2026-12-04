using BluettiWatcher.Io.Ble;

namespace BluettiWatcher.Tests;

/// <summary>
/// What an open cut at its cap holds of the station (its device and services) is closed at once, race-safe, so this process
/// keeps no reference that would hold the station's link (design.md §3 Bluetooth reader).
/// </summary>
public class BleHandlesTests
{
    /// <summary>Counts the live objects the way the connector does; each fake says how often it was disposed.</summary>
    private sealed class World
    {
        private int _live;
        public List<string> Log { get; } = [];
        public int Live => Volatile.Read(ref _live);
        public BleHandles Handles() => new(d => Interlocked.Add(ref _live, d), Log.Add);
    }

    private sealed class Handle(Action? onDispose = null) : IDisposable
    {
        private int _disposed;
        public int Disposed => Volatile.Read(ref _disposed);

        public void Dispose()
        {
            // The test's own using disposes again at its end: only the first call acts.
            if (Interlocked.Increment(ref _disposed) == 1) onDispose?.Invoke();
        }
    }

    [Fact]
    public async Task CloseOnCancel_TheCapCuts_EveryObjectIsClosedOnceAndNoneIsLive()
    {
        var world = new World();
        var handles = world.Handles();
        using var cap = new CancellationTokenSource();
        using var release = handles.CloseOnCancel(TimeProvider.System, cap.Token);
        using Handle device = new(), service1 = new(), service2 = new();
        Assert.True(handles.Add(device));
        Assert.True(handles.Add(service1));
        Assert.True(handles.Add(service2));
        Assert.Equal(3, world.Live);
        await cap.CancelAsync();
        await handles.Closing;
        Assert.Equal((1, 1, 1, 0), (device.Disposed, service1.Disposed, service2.Disposed, world.Live));
    }

    /// <summary>The hung call returns after the cap: what it hands over is disposed at once and refused, never used.</summary>
    [Fact]
    public void Add_AfterTheClose_DisposesAtOnceAndRefuses()
    {
        var world = new World();
        var handles = world.Handles();
        handles.Close();
        using var late = new Handle();
        Assert.False(handles.Add(late));
        Assert.Equal((1, 0), (late.Disposed, world.Live));
    }

    [Fact]
    public void Close_Twice_DisposesEachObjectOnce()
    {
        var world = new World();
        var handles = world.Handles();
        using var device = new Handle();
        handles.Add(device);
        handles.Close();
        handles.Close();
        Assert.Equal((1, 0), (device.Disposed, world.Live));
    }

    /// <summary>A Windows close that blocks runs on a pool thread: the cap's cancel returns, and the block is logged after 2 s.</summary>
    [Fact]
    public async Task CloseOnCancel_TheCloseBlocks_TheCancelReturnsAndTheBlockIsLogged()
    {
        var world = new World();
        var handles = world.Handles();
        using var gate = new ManualResetEventSlim();
        using var device = new Handle(() => gate.Wait(TestContext.Current.CancellationToken));
        handles.Add(device);
        using var cap = new CancellationTokenSource();
        using var release = handles.CloseOnCancel(new ImmediateTimers(), cap.Token);
        await cap.CancelAsync();   // returns while the close is blocked
        await handles.Closing;
        Assert.Contains("still runs after 2 s", Assert.Single(world.Log), StringComparison.Ordinal);
        Assert.Equal(1, world.Live);
        gate.Set();
        Assert.True(SpinWait.SpinUntil(() => world.Live == 0, TimeSpan.FromSeconds(5)), "the close did not end within 5 s of the gate opening");
    }

    [Fact]
    public void Close_OneObjectThrows_TheOthersAreClosedAndItIsLogged()
    {
        var world = new World();
        var handles = world.Handles();
        using var device = new Handle();
        handles.Add(device);
        using var service = new Handle(() => throw new ObjectDisposedException("service"));
        handles.Add(service);
        handles.Close();
        Assert.Equal((1, 0), (device.Disposed, world.Live));
        Assert.Contains("closing a Bluetooth object of the station failed: ObjectDisposedException", Assert.Single(world.Log), StringComparison.Ordinal);
    }

    /// <summary>A clock whose timers fire at once.</summary>
    private sealed class ImmediateTimers : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != Timeout.InfiniteTimeSpan) ThreadPool.QueueUserWorkItem(_ => callback(state));
            return new NoTimer();
        }

        private sealed class NoTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
