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
        public BleCloser Closer { get; }

        public World() => Closer = new BleCloser(Log.Add);
        public int Live => Volatile.Read(ref _live);
        public BleHandles Handles() => new(d => Interlocked.Add(ref _live, d), Log.Add, Closer);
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

    /// <summary>A WinRT close that throws a cancellation is that object's failure alone: every other object is still closed.</summary>
    [Fact]
    public void Close_OneObjectThrowsACancellation_TheOthersAreClosedAndCountedDown()
    {
        var world = new World();
        var handles = world.Handles();
        using var device = new Handle();
        handles.Add(device);
        using var service = new Handle(() => throw new OperationCanceledException("service"));
        handles.Add(service);
        handles.Close();
        Assert.Equal((1, 0), (device.Disposed, world.Live));
    }

    /// <summary>
    /// The connector hands a link over only when the handles are not closed after the cut's registration is disposed: the
    /// cut must mark them closed before its callback returns, not later on another thread.
    /// </summary>
    [Fact]
    public void CloseOnCancel_TheCapCuts_ClosedBeforeTheCancelReturns()
    {
        var world = new World();
        var handles = world.Handles();
        using var gate = new ManualResetEventSlim();
        using var blocker = new Handle(() => gate.Wait(TestContext.Current.CancellationToken));
        handles.Add(blocker);
        using var cap = new CancellationTokenSource();
        using var release = handles.CloseOnCancel(TimeProvider.System, cap.Token);
        cap.Cancel();
        bool closed = handles.Closed;
        gate.Set();
        Assert.True(closed);
    }

    /// <summary>Services a hung lookup hands over after the close are each disposed at once, and the lookup is refused.</summary>
    [Fact]
    public void AddAll_AfterTheClose_DisposesEveryItemAndRefuses()
    {
        var world = new World();
        var handles = world.Handles();
        handles.Close();
        using Handle service1 = new(), service2 = new();
        Assert.False(handles.AddAll([service1, service2]));
        Assert.Equal((1, 1, 0), (service1.Disposed, service2.Disposed, world.Live));
    }

    /// <summary>Closes that block run one at a time on the reader's one closer: each blocked cut waits in its queue, none pins another thread.</summary>
    [Fact]
    public void CloseOnCancel_ManyCutsWhileACloseBlocks_OneCloseRunsAndTheRestWait()
    {
        var world = new World();
        using var gate = new ManualResetEventSlim();
        int entered = 0;
        var cuts = new List<(CancellationTokenSource Cap, CancellationTokenRegistration Release, Handle Device)>();
        for (int i = 0; i < 5; i++)
        {
            var handles = world.Handles();
            var device = new Handle(() => { Interlocked.Increment(ref entered); gate.Wait(TestContext.Current.CancellationToken); });
            handles.Add(device);
            var cap = new CancellationTokenSource();
            cuts.Add((cap, handles.CloseOnCancel(TimeProvider.System, cap.Token), device));
        }
        try
        {
            foreach (var cut in cuts) cut.Cap.Cancel();
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref entered) == 1, TimeSpan.FromSeconds(5)), "no close started within 5 s");
            Assert.Equal((1, 5), (Volatile.Read(ref entered), world.Closer.Pending));
            gate.Set();
            Assert.True(SpinWait.SpinUntil(() => world.Live == 0, TimeSpan.FromSeconds(5)), "the closes did not end within 5 s of the gate opening");
            Assert.Equal((5, 0), (Volatile.Read(ref entered), world.Closer.Pending));
        }
        finally
        {
            gate.Set();
            foreach (var cut in cuts) { cut.Release.Dispose(); cut.Cap.Dispose(); cut.Device.Dispose(); }
        }
    }

    /// <summary>A closer whose queue is full refuses more: the cut's objects stay open and counted, and that is logged.</summary>
    [Fact]
    public void CloseOnCancel_QueueFullBehindABlockedClose_RefusesAndLogs()
    {
        var world = new World();
        using var gate = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var cuts = new List<(CancellationTokenSource Cap, CancellationTokenRegistration Release, Handle Device)>();
        for (int i = 0; i < BleCloser.Capacity + 3; i++)
        {
            var handles = world.Handles();
            var device = new Handle(i == 0 ? () => { started.Set(); gate.Wait(TestContext.Current.CancellationToken); } : null);
            handles.Add(device);
            var cap = new CancellationTokenSource();
            cuts.Add((cap, handles.CloseOnCancel(TimeProvider.System, cap.Token), device));
        }
        try
        {
            cuts[0].Cap.Cancel();
            Assert.True(started.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken), "the first close did not start within 5 s");
            foreach (var cut in cuts.Skip(1)) cut.Cap.Cancel();
            // One running, Capacity waiting; the last two refused and still live.
            Assert.Equal((BleCloser.Capacity + 1, BleCloser.Capacity + 3), (world.Closer.Pending, world.Live));
            Assert.Equal(2, world.Log.Count(l => l.Contains("stay open", StringComparison.Ordinal)));
        }
        finally
        {
            gate.Set();
            foreach (var cut in cuts) { cut.Release.Dispose(); cut.Cap.Dispose(); cut.Device.Dispose(); }
        }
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
