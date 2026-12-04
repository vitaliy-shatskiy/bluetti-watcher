using System.Globalization;

namespace BluettiWatcher.Io.Ble;

/// <summary>
/// The WinRT objects one open holds for the station: its BluetoothLEDevice and every GATT service it got. Windows drops a
/// link once no app holds a reference to the device (learn.microsoft.com, Windows GATT client: disposing all references
/// triggers a disconnect), so an open cut at its cap closes them at once instead of after the hung call returns, which may
/// be never. Race-safe: the cut marks the handles closed before its callback returns (so a handover after the cut's
/// registration is disposed sees it), an object added after the close is disposed at once, each object is disposed once,
/// and the cut's close runs on the reader's <see cref="BleCloser"/>, never on the thread that cancels (the cap's timer).
/// </summary>
internal sealed class BleHandles(Action<int> counted, Action<string> log, BleCloser closer)
{
    /// <summary>A close still running this long is logged: a Bluetooth call that blocks its own release.</summary>
    public static readonly TimeSpan SlowClose = TimeSpan.FromSeconds(2);
    private readonly Lock _lock = new();
    private readonly List<IDisposable> _held = [];
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _closed;

    public bool Closed
    {
        get { lock (_lock) return _closed; }
    }

    /// <summary>The close started by <see cref="CloseOnCancel"/> and its slow-close line, or a completed task.</summary>
    public Task Closing { get; private set; } = Task.CompletedTask;

    /// <summary>Completes once every object held at the close has been disposed (or failed to).</summary>
    public Task Released => _released.Task;

    /// <summary>Holds <paramref name="item"/> until the close; false, and the item disposed at once, when the close came first.</summary>
    public bool Add(IDisposable item)
    {
        counted(1);
        lock (_lock)
        {
            if (!_closed)
            {
                _held.Add(item);
                return true;
            }
        }
        Release(item);
        return false;
    }

    /// <summary>Holds every item (each refused one disposed at once); false when the close came first for any of them.</summary>
    public bool AddAll<T>(IReadOnlyList<T> items) where T : IDisposable
    {
        bool kept = true;
        foreach (var item in items) kept &= Add(item);
        return kept;
    }

    /// <summary>Disposes every object held, newest first (the services, then the device), on this thread; later calls do nothing.</summary>
    public void Close()
    {
        if (Detach() is { } items) ReleaseAll(items);
    }

    /// <summary>
    /// Closes when <paramref name="ct"/> is cancelled: marked closed inside the callback, disposed on the reader's closer; a
    /// close still not done after <see cref="SlowClose"/> is logged with the closes pending.
    /// </summary>
    public CancellationTokenRegistration CloseOnCancel(TimeProvider time, CancellationToken ct) =>
        ct.Register(() => Closing = CloseQueued(time));

    private Task CloseQueued(TimeProvider time)
    {
        if (Detach() is not { } items) return Task.CompletedTask;
        closer.Post(() => ReleaseAll(items));
        return WarnIfSlowAsync(time);
    }

    private async Task WarnIfSlowAsync(TimeProvider time)
    {
        try
        {
            await Released.WaitAsync(SlowClose, time);
        }
        catch (TimeoutException)
        {
            log(string.Create(CultureInfo.InvariantCulture,
                $"native BLE: closing the station's Bluetooth objects after a cut open still runs after {SlowClose.TotalSeconds:0} s (a Windows call blocks its release); {closer.Pending} close(s) pending"));
        }
    }

    /// <summary>Marks the handles closed and takes what they held; null when already closed.</summary>
    private IDisposable[]? Detach()
    {
        lock (_lock)
        {
            if (_closed) return null;
            _closed = true;
            IDisposable[] items = [.. _held];
            _held.Clear();
            return items;
        }
    }

    private void ReleaseAll(IDisposable[] items)
    {
        for (int i = items.Length - 1; i >= 0; i--) Release(items[i]);
        _released.TrySetResult();
    }

    private void Release(IDisposable item)
    {
        try
        {
            item.Dispose();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Any failure, a cancellation from a WinRT close included, is this object's alone: the others are still closed.
            log(string.Create(CultureInfo.InvariantCulture, $"native BLE: closing a Bluetooth object of the station failed: {e.GetType().Name}: {e.Message}"));
        }
        finally
        {
            counted(-1);
        }
    }
}
