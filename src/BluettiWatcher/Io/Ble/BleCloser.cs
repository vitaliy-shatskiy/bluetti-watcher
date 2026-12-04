using System.Globalization;
using System.Threading.Channels;

namespace BluettiWatcher.Io.Ble;

/// <summary>
/// The one worker that closes what cut opens held, one close at a time: a Windows close that blocks pins this worker only,
/// never one pool thread per cut. At most <see cref="Capacity"/> closes wait behind it; a cut past that leaves its objects
/// open (still counted as live) and says so.
/// </summary>
internal sealed class BleCloser
{
    public const int Capacity = 32;
    private readonly Channel<Action> _queue;
    private int _pending;

    public BleCloser(Action<string> log)
    {
        _queue = Channel.CreateBounded<Action>(new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true },
            _ =>
            {
                Interlocked.Decrement(ref _pending);
                log(string.Create(CultureInfo.InvariantCulture,
                    $"native BLE: {Capacity} closes of cut opens already wait behind a close that does not return; this cut's Bluetooth objects stay open"));
            });
        _ = Task.Run(RunAsync);
    }

    /// <summary>Closes queued or running now; above 0 for long = a Windows close that does not return.</summary>
    public int Pending => Volatile.Read(ref _pending);

    /// <summary>Queues <paramref name="close"/>, which must not throw; it runs after every close queued before it.</summary>
    public void Post(Action close)
    {
        Interlocked.Increment(ref _pending);
        _queue.Writer.TryWrite(close);
    }

    private async Task RunAsync()
    {
        await foreach (var close in _queue.Reader.ReadAllAsync())
        {
            try
            {
                close();
            }
            finally
            {
                Interlocked.Decrement(ref _pending);
            }
        }
    }
}
