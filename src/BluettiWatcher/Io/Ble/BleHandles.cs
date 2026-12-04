namespace BluettiWatcher.Io.Ble;

/// <summary>
/// The WinRT objects one open holds for the station: its BluetoothLEDevice and every GATT service it got. Windows drops a
/// link once no app holds a reference to the device (learn.microsoft.com, Windows GATT client: disposing all references
/// triggers a disconnect), so an open cut at its cap closes them at once instead of after the hung call returns, which may
/// be never. Race-safe: an object added after the close is disposed at once, each object is disposed once, and the close
/// never runs on the thread that cancels (the cap's timer).
/// </summary>
internal sealed class BleHandles(Action<int> counted, Action<string> log)
{
    /// <summary>A close still running this long is logged: a Bluetooth call that blocks its own release.</summary>
    public static readonly TimeSpan SlowClose = TimeSpan.FromSeconds(2);
    private readonly Lock _lock = new();
    private readonly List<IDisposable> _held = [];
    private bool _closed;

    public bool Closed
    {
        get { lock (_lock) return _closed; }
    }

    /// <summary>The close started by <see cref="CloseOnCancel"/>, or a completed task.</summary>
    public Task Closing { get; private set; } = Task.CompletedTask;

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

    /// <summary>Disposes every object held, newest first (the services, then the device); later calls do nothing.</summary>
    public void Close()
    {
        IDisposable[] items;
        lock (_lock)
        {
            if (_closed) return;
            _closed = true;
            items = [.. _held];
            _held.Clear();
        }
        for (int i = items.Length - 1; i >= 0; i--) Release(items[i]);
    }

    /// <summary>Closes when <paramref name="ct"/> is cancelled, on a pool thread; a close still blocked after <see cref="SlowClose"/> is logged.</summary>
    public CancellationTokenRegistration CloseOnCancel(TimeProvider time, CancellationToken ct) =>
        ct.Register(() => Closing = CloseOffThreadAsync(time));

    private async Task CloseOffThreadAsync(TimeProvider time)
    {
        var close = Task.Run(Close);
        try
        {
            await close.WaitAsync(SlowClose, time);
        }
        catch (TimeoutException)
        {
            log(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"native BLE: closing the station's Bluetooth objects after a cut open still runs after {SlowClose.TotalSeconds:0} s (a Windows call blocks its release)"));
        }
    }

    private void Release(IDisposable item)
    {
        try
        {
            item.Dispose();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // One object that fails to close never keeps the others open.
            log($"native BLE: closing a Bluetooth object of the station failed: {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            counted(-1);
        }
    }
}
