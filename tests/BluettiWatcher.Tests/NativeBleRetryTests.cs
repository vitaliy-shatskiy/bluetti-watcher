using BluettiWatcher.Decision;
using BluettiWatcher.Io.Ble;

namespace BluettiWatcher.Tests;

/// <summary>A Bluetooth failure inside one poll is retried over Bluetooth before the poll is given to the cloud.</summary>
public class NativeBleRetryTests
{
    private static readonly Reading Full = new(85, 0, 345, "INVERTER_OUTPUT", 120, 12, 2301, 50, GridVolt: 224.6, GridHz: 50);

    private static ushort[] Regs(int start, int quantity)
    {
        var values = new Dictionary<int, ushort> { [36] = 120, [37] = 0, [38] = 345, [39] = 12, [43] = 85, [70] = 1, [71] = 2301, [74] = 500, [77] = 2246, [80] = 500 };
        return [.. Enumerable.Range(start, quantity).Select(a => values.GetValueOrDefault(a))];
    }

    private static IEnumerable<byte[]> Mtu20(ReadRequest r) => ModbusFrameTests.Answer(Regs(r.Start, r.Quantity)).Chunk(20);

    private static NativeBleReader Reader(IBleConnector c, List<string> log, int timeoutSec = 10, double commandSec = 0.3) =>
        new(new StationConfig { Mac = "AA:BB:CC:DD:EE:FF", Type = "AC200PL", ReaderTimeoutSec = timeoutSec }, c, log.Add, TimeSpan.FromSeconds(commandSec));

    [Theory]
    [InlineData("the station has no ff01/ff02 characteristic")]
    [InlineData("GATT Unreachable after 3 tries")]
    public async Task ReadAsync_FirstOpenFails_OpensOnceMoreAndReadsOverBluetooth(string failure)
    {
        await using var link = new ScriptedLink(Mtu20);
        var opens = new Queue<BleOpen>([new BleOpen(null, failure), new BleOpen(link, null)]);
        var conn = new ScriptedConnector(opens.Dequeue);
        var log = new List<string>();
        var r = await Reader(conn, log).ReadAsync(CancellationToken.None);
        Assert.Equal(Full, r);
        Assert.Equal(2, conn.Opens);
        Assert.Contains($"connection opened at the second try (first: {failure})", Assert.Single(log), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadAsync_EveryOpenFails_StopsAfterTheSecondOpen()
    {
        var conn = new ScriptedConnector(() => new BleOpen(null, "GATT Unreachable after 3 tries"));
        var log = new List<string>();
        Assert.Null(await Reader(conn, log).ReadAsync(CancellationToken.None));
        Assert.Equal(2, conn.Opens);
        Assert.Contains("GATT Unreachable", Assert.Single(log), StringComparison.Ordinal);
    }

    /// <summary>
    /// An open that never completes (a WinRT call ignoring its cancellation) is cut at its own cap, so the retry and the
    /// register reads still fit inside readerTimeoutSec instead of the whole budget going to the hung open.
    /// </summary>
    [Fact]
    public async Task ReadAsync_FirstOpenHangs_IsCutAtItsCapAndTheRetryReadsOverBluetooth()
    {
        await using var link = new ScriptedLink(Mtu20);
        var conn = new SequenceConnector(n => n == 1 ? new TaskCompletionSource<BleOpen>().Task : Task.FromResult(new BleOpen(link, null)));
        var log = new List<string>();
        var r = await Reader(conn, log, timeoutSec: 1).ReadAsync(CancellationToken.None);
        Assert.Equal(Full, r);
        Assert.Equal(2, conn.Opens);
        Assert.Contains("connection opened at the second try (first: the connection did not open within 0.4 s)", Assert.Single(log), StringComparison.Ordinal);
    }

    /// <summary>
    /// Both opens hang: each is cut at its cap. The clock fires the caps at once and never the poll's budget, so the outcome
    /// does not depend on how late a loaded machine runs a timer (two caps of 0.4 s left only 0.2 s to the 1 s budget).
    /// </summary>
    [Fact]
    public async Task ReadAsync_EveryOpenHangs_IsNoReadingNamingTheOpenCap()
    {
        var conn = new SequenceConnector(_ => new TaskCompletionSource<BleOpen>().Task);
        var log = new List<string>();
        var clock = new CapsOnlyClock(TimeSpan.FromSeconds(1));
        var reader = new NativeBleReader(new StationConfig { Mac = "AA:BB:CC:DD:EE:FF", Type = "AC200PL", ReaderTimeoutSec = 1 }, conn, log.Add,
            TimeSpan.FromSeconds(0.3), time: clock);
        Assert.Null(await reader.ReadAsync(CancellationToken.None));
        Assert.Equal(2, conn.Opens);
        Assert.Contains("no reading: the connection did not open within 0.4 s", Assert.Single(log), StringComparison.Ordinal);
        Assert.Contains(TimeSpan.FromSeconds(1), clock.Held);   // the poll's budget runs on the reader's clock
    }

    /// <summary>
    /// An open cut at its cap names the step it hung in (the last the connector reported): the log then tells a station
    /// Windows never connected to from a GATT setup that stalled after the connection.
    /// </summary>
    [Fact]
    public async Task ReadAsync_OpenHangsInAStep_TheMissNamesThatStep()
    {
        var conn = new SequenceConnector(_ => new TaskCompletionSource<BleOpen>().Task, "finding the device", "GATT services, try 2 (the last answered Unreachable)");
        var log = new List<string>();
        var reader = new NativeBleReader(new StationConfig { Mac = "AA:BB:CC:DD:EE:FF", Type = "AC200PL", ReaderTimeoutSec = 1 }, conn, log.Add,
            TimeSpan.FromSeconds(0.3), time: new CapsOnlyClock(TimeSpan.FromSeconds(1)));
        Assert.Null(await reader.ReadAsync(CancellationToken.None));
        Assert.Contains("no reading: the connection did not open within 0.4 s (hung in: GATT services, try 2 (the last answered Unreachable))",
            Assert.Single(log), StringComparison.Ordinal);
    }

    private const string HeldLine = "Windows still reports the station Connected";

    /// <summary>Two polls whose every open is cut at their caps, Windows still reporting the station Connected: one line says this process holds nothing of it.</summary>
    [Fact]
    public async Task ReadAsync_TwoPollsHangWhileWindowsReportsConnected_LogsTheHeldLinkOnce()
    {
        var log = new List<string>();
        await Poll(HangingReader(new SequenceConnector(_ => new TaskCompletionSource<BleOpen>().Task), log), 6);
        Assert.Contains("this process holds no device or service object of the station", Assert.Single(log, l => l.Contains(HeldLine, StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    /// <summary>Windows reporting the station anything but Connected (off, out of reach) is no held link: nothing is said.</summary>
    [Fact]
    public async Task ReadAsync_PollsHangWhileWindowsReportsDisconnected_SaysNothing()
    {
        var log = new List<string>();
        await Poll(HangingReader(new SequenceConnector(_ => new TaskCompletionSource<BleOpen>().Task) { LinkState = "Disconnected" }, log), 6);
        Assert.DoesNotContain(log, l => l.Contains(HeldLine, StringComparison.Ordinal));
    }

    /// <summary>A poll that reads (here after one hung open) ends the run: hung polls around it never add up.</summary>
    [Fact]
    public async Task ReadAsync_APollReadsBetweenHungOnes_SaysNothing()
    {
        await using var link = new ScriptedLink(Mtu20);
        var log = new List<string>();
        // Opens 3 and 4 are the second poll's: the first hangs, the retry reads.
        var conn = new SequenceConnector(n => n == 4 ? Task.FromResult(new BleOpen(link, null)) : new TaskCompletionSource<BleOpen>().Task);
        await Poll(HangingReader(conn, log), 3);
        Assert.DoesNotContain(log, l => l.Contains(HeldLine, StringComparison.Ordinal));
    }

    /// <summary>A poll whose opens fail without hanging (the station not found) ends the run.</summary>
    [Fact]
    public async Task ReadAsync_APollFailsWithoutAHang_SaysNothing()
    {
        var log = new List<string>();
        // Opens 3 and 4 are the second poll's: not found, not hung.
        var conn = new SequenceConnector(n => n is 3 or 4 ? Task.FromResult(new BleOpen(null, "the station was not found at its address")) : new TaskCompletionSource<BleOpen>().Task);
        await Poll(HangingReader(conn, log), 3);
        Assert.DoesNotContain(log, l => l.Contains(HeldLine, StringComparison.Ordinal));
    }

    /// <summary>
    /// A read past its hard bound (a write that never returns) and the poll that finds it still running are hung polls too.
    /// Every timer up to the hard bound fires at once here; the probe's 5 s cap never does (the probe answers), and the 2-minute give-up runs on the real clock and is not reached.
    /// </summary>
    [Fact]
    public async Task ReadAsync_AReadPastItsBoundThenStillRunning_CountsAsHung()
    {
        await using var link = new GatedLink(new TaskCompletionSource().Task, _ => []);
        var log = new List<string>();
        var reader = HangingReader(new SequenceConnector(_ => Task.FromResult(new BleOpen(link, null))), log, new CapsOnlyClock(TimeSpan.FromSeconds(4)));
        await Poll(reader, 2);
        Assert.True(reader.BluetoothStalled);
        Assert.Single(log, l => l.Contains(HeldLine, StringComparison.Ordinal));
    }

    /// <summary>The page's station scan holds the radio: a poll during it is no Bluetooth read and no hung poll.</summary>
    [Fact]
    public async Task ReadAsync_DuringAStationScan_NotAHungPoll()
    {
        var log = new List<string>();
        var reader = HangingReader(new SequenceConnector(_ => new TaskCompletionSource<BleOpen>().Task), log);
        Assert.True(reader.TryStartScan());
        await Poll(reader, 6);
        Assert.DoesNotContain(log, l => l.Contains(HeldLine, StringComparison.Ordinal));
    }

    private static async Task Poll(NativeBleReader reader, int polls)
    {
        for (int i = 0; i < polls; i++) _ = await reader.ReadAsync(CancellationToken.None);
    }

    private static NativeBleReader HangingReader(SequenceConnector conn, List<string> log, TimeProvider? readerClock = null) =>
        new(new StationConfig { Mac = "AA:BB:CC:DD:EE:FF", Type = "AC200PL", ReaderTimeoutSec = 1 }, conn, log.Add,
            TimeSpan.FromSeconds(0.3), time: readerClock ?? new CapsOnlyClock(TimeSpan.FromSeconds(1)));

    /// <summary>A clock whose timers shorter than <c>hold</c>, or of a duration in <c>alsoFire</c>, fire at once and whose other ones never fire.</summary>
    private sealed class CapsOnlyClock(TimeSpan hold, params TimeSpan[] alsoFire) : TimeProvider
    {
        private readonly System.Collections.Concurrent.ConcurrentBag<TimeSpan> _held = [];

        public IReadOnlyCollection<TimeSpan> Held => _held;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime >= hold && !alsoFire.Contains(dueTime)) _held.Add(dueTime);
            else if (dueTime != Timeout.InfiniteTimeSpan) ThreadPool.QueueUserWorkItem(_ => callback(state));
            return new NoTimer();
        }

        private sealed class NoTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>An open whose cap ends while it is still going: a link it hands over late is released, never left open.</summary>
    [Fact]
    public async Task ReadAsync_HungOpenCompletesLate_ItsLinkIsReleased()
    {
        var late = new TaskCompletionSource<BleOpen>();
        await using var lateLink = new ScriptedLink(Mtu20);
        await using var link = new ScriptedLink(Mtu20);
        var conn = new SequenceConnector(n => n == 1 ? late.Task : Task.FromResult(new BleOpen(link, null)));
        Assert.Equal(Full, await Reader(conn, [], timeoutSec: 1).ReadAsync(CancellationToken.None));
        late.SetResult(new BleOpen(lateLink, null));
        Assert.True(lateLink.Disposed);
    }

    /// <summary>The fields read before the poll's budget ran out are this poll's own: they make a partial reading, never nothing.</summary>
    [Fact]
    public async Task ReadAsync_BudgetRunsOutAfterTheFirstBlock_KeepsThePartialReadingAndNamesTheWait()
    {
        await using var link = new ScriptedLink(r => r.Start == 36 ? Mtu20(r) : []);
        var log = new List<string>();
        var r = await Reader(new ScriptedConnector(() => new BleOpen(link, null)), log, timeoutSec: 1, commandSec: 5).ReadAsync(CancellationToken.None);
        Assert.Equal(85, r?.Soc);
        Assert.Equal(345, r?.OutAc);
        Assert.Null(r?.GridVolt);
        Assert.Contains("partial reading: readerTimeoutSec (1 s) ran out waiting for registers 70+11", Assert.Single(log), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadAsync_BudgetRunsOutBeforeAnyAnswer_IsNoReadingNamingTheWait()
    {
        await using var link = new ScriptedLink(_ => []);
        var log = new List<string>();
        Assert.Null(await Reader(new ScriptedConnector(() => new BleOpen(link, null)), log, timeoutSec: 1, commandSec: 5).ReadAsync(CancellationToken.None));
        Assert.Contains("no reading: readerTimeoutSec (1 s) ran out waiting for registers 36+8", Assert.Single(log), StringComparison.Ordinal);
    }

    /// <summary>A connector answering each open (numbered from 1) with the task the script gives; a never-completing task ignores its cancellation.</summary>
    /// <remarks>Each open holds one device object through the production <see cref="BleHandles"/>, closed at its cap as the WinRT connector's is.</remarks>
    private sealed class SequenceConnector(Func<int, CancellationToken, Task<BleOpen>> open, params string[] stages) : IBleConnector
    {
        private readonly BleCloser _closer = new(_ => { });
        private readonly System.Collections.Concurrent.ConcurrentQueue<BleHandles> _held = new();
        private int _live;

        public SequenceConnector(Func<int, Task<BleOpen>> open, params string[] stages) : this((n, _) => open(n), stages) { }

        public int Opens { get; private set; }

        public int LiveHandles => Volatile.Read(ref _live);

        /// <summary>What Windows reports for the link; Connected unless a test says otherwise.</summary>
        public string? LinkState { get; init; } = "Connected";

        /// <summary>A probe that never returns and ignores its cancellation.</summary>
        public bool ProbeHangs { get; init; }

        /// <summary>The token of each probe started.</summary>
        public System.Collections.Concurrent.ConcurrentQueue<CancellationToken> Probes { get; } = new();

        public async Task<string?> LinkStateAsync(ulong address, CancellationToken ct)
        {
            Probes.Enqueue(ct);
            if (ProbeHangs) await new TaskCompletionSource().Task;
            // Windows answers once the cut opens' objects are closed.
            await Task.WhenAll(_held.Select(h => h.Released));
            return LinkState;
        }

        public Task<BleOpen> OpenAsync(ulong address, Action<string> stage, CancellationToken ct)
        {
            var handles = new BleHandles(d => Interlocked.Add(ref _live, d), _ => { }, _closer);
            var release = handles.CloseOnCancel(TimeProvider.System, ct);
            handles.Add(NoOpDevice);
            _held.Enqueue(handles);
            foreach (var s in stages) stage(s);
            var task = open(++Opens, ct);
            // An open that ended hands its objects to the link or drops them: closed here, as the fake link owns none.
            if (task.IsCompleted) Drop(release, handles);
            else _ = task.ContinueWith(_ => Drop(release, handles), TaskScheduler.Default);
            return task;
        }

        private static void Drop(CancellationTokenRegistration release, BleHandles handles)
        {
            release.Dispose();
            handles.Close();
        }

        /// <summary>Closing it does nothing, so every open holds the same one.</summary>
        private static readonly Device NoOpDevice = new();

        private sealed class Device : IDisposable
        {
            public void Dispose() { }
        }
    }

    /// <summary>
    /// A cut open whose closed objects throw (a disposed service, a COM error of the pending call) is still a cut: the
    /// second try runs. Only the open's own cap timer fires, so the throw always comes before the reader's wait gives up.
    /// </summary>
    [Fact]
    public async Task ReadAsync_CutOpenThrowsAfterItsClose_TheSecondTryStillRuns()
    {
        await using var link = new ScriptedLink(Mtu20);
        var conn = new SequenceConnector((n, ct) => n == 1 ? ThrowsWhenCut(ct) : Task.FromResult(new BleOpen(link, null)));
        var log = new List<string>();
        var reader = new NativeBleReader(new StationConfig { Mac = "AA:BB:CC:DD:EE:FF", Type = "AC200PL", ReaderTimeoutSec = 1 }, conn, log.Add,
            TimeSpan.FromSeconds(0.3), time: new FirstOfPairClock(TimeSpan.FromSeconds(0.4)));
        Assert.Equal(Full, await reader.ReadAsync(CancellationToken.None));
        Assert.Equal(2, conn.Opens);
    }

    private static Task<BleOpen> ThrowsWhenCut(CancellationToken ct)
    {
        var open = new TaskCompletionSource<BleOpen>(TaskCreationOptions.RunContinuationsAsynchronously);
        ct.UnsafeRegister(_ => open.TrySetException(new ObjectDisposedException("GattDeviceService")), null);
        return open.Task;
    }

    /// <summary>
    /// A probe that hangs is cancelled at its cap, and no other starts while it is pending: a second run of hung polls says
    /// the state is unknown without asking Windows again.
    /// </summary>
    [Fact]
    public async Task ReadAsync_ProbeHangs_CancelledAtItsCapAndNotStartedAgainWhilePending()
    {
        await using var link = new ScriptedLink(Mtu20);
        var log = new List<string>();
        // Polls 1-2 hang, poll 3 reads (open 5), polls 4-5 hang: two runs of hung polls.
        var conn = new SequenceConnector(n => n == 5 ? Task.FromResult(new BleOpen(link, null)) : new TaskCompletionSource<BleOpen>().Task) { ProbeHangs = true };
        await Poll(HangingReader(conn, log, new CapsOnlyClock(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5))), 5);
        Assert.True(SpinWait.SpinUntil(() => conn.Probes.TryPeek(out var t) && t.IsCancellationRequested, TimeSpan.FromSeconds(5)), "the probe was not cancelled within 5 s");
        Assert.Single(conn.Probes);
        Assert.Equal(2, log.Count(l => l.Contains("did not say the station's link state", StringComparison.Ordinal)));
    }

    /// <summary>A clock whose timers of <c>due</c> fire at once in odd turns (an open's cap timer, created first) and never in even ones; every other timer never fires.</summary>
    private sealed class FirstOfPairClock(TimeSpan due) : TimeProvider
    {
        private int _count;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime == due && Interlocked.Increment(ref _count) % 2 == 1) ThreadPool.QueueUserWorkItem(_ => callback(state));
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
