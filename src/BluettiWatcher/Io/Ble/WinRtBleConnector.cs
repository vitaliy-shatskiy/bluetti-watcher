using System.Globalization;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Storage.Streams;

namespace BluettiWatcher.Io.Ble;

/// <summary>
/// Opens the station through the Windows Bluetooth LE stack (WinRT GATT). No pairing, no protection level, no encryption:
/// a plain GATT connection, the notification subscription on ff01 (its client configuration descriptor) and read
/// requests on ff02.
/// </summary>
internal sealed class WinRtBleConnector(Action<string> log, TimeProvider time) : IBleConnector
{
    /// <summary>Closes what cut opens held, one at a time (<see cref="BleCloser"/>).</summary>
    private readonly BleCloser _closer = new(log);

    /// <summary>The station's WinRT objects this process holds now (devices and services, every open and probe).</summary>
    private int _live;

    public int LiveHandles => Volatile.Read(ref _live);

    private BleHandles NewHandles() => new(d => Interlocked.Add(ref _live, d), log, _closer);

    /// <summary>The station answers on this characteristic (notifications).</summary>
    internal static readonly Guid NotifyUuid = new("0000ff01-0000-1000-8000-00805f9b34fb");
    /// <summary>Read requests go to this characteristic.</summary>
    internal static readonly Guid WriteUuid = new("0000ff02-0000-1000-8000-00805f9b34fb");
    /// <summary>Windows often reports a sleeping link Unreachable once; a few tries within the poll's budget.</summary>
    private const int ServiceAttempts = 3;
    /// <summary>Well inside readerTimeoutSec (30 s by default): the open after it still has time.</summary>
    internal static readonly TimeSpan ScanCap = TimeSpan.FromSeconds(8);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The link is disposed in finally unless handed over in BleOpen; the reader disposes it (await using).")]
    public async Task<BleOpen> OpenAsync(ulong address, Action<string> stage, CancellationToken ct)
    {
        // ct is cancelled at the open's cap: what the open holds is closed then, not when the hung call returns.
        var handles = NewHandles();
        using var release = handles.CloseOnCancel(time, ct);
        bool scanned = false;
        var (device, notFound) = await FindAsync(
            async c =>
            {
                stage(scanned ? "finding the device after the scan" : "finding the device");
                return await BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask(c);
            },
            (cap, c) =>
            {
                scanned = true;
                stage("scanning for its advertisement");
                return ScanAsync(address, cap, c);
            }, ct);
        if (device is null) return new BleOpen(null, notFound);
        // A device that came after the cap is disposed by Add and never used.
        if (!handles.Add(device)) throw new OperationCanceledException("the open was closed at its cap", ct);
        WinRtBleLink? link = null;
        try
        {
            link = new WinRtBleLink(device, handles);
            string? failure = await link.InitAsync(ServiceAttempts, stage, ct);
            if (failure is not null) return new BleOpen(null, failure);
            // From here the reader owns the link: a cancellation no longer closes it under the reader. A cut marks the
            // handles closed inside its callback and DisposeAsync waits for a running callback, so the check below is final.
            await release.DisposeAsync();
            if (handles.Closed) return new BleOpen(null, "the connection was closed at its cap");
            var open = new BleOpen(link, null);
            link = null;   // handed over: the reader disposes it
            return open;
        }
        finally
        {
            if (link is not null) await link.DisposeAsync();
        }
    }

    /// <summary>Asks for the device object only, which connects nothing: a station Windows reports Connected while no open completes is a link this PC holds.</summary>
    public async Task<string?> LinkStateAsync(ulong address, CancellationToken ct)
    {
        var handles = NewHandles();
        try
        {
            var device = await BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask(ct);
            return device is not null && handles.Add(device) ? device.ConnectionStatus.ToString() : null;
        }
        finally
        {
            handles.Close();
        }
    }

    /// <summary>
    /// Windows answers null for an unpaired device it has not seen advertise since boot, and nothing else makes it look:
    /// on null, a short scan for the address, then one more open.
    /// </summary>
    internal static async Task<(T? Device, string? NotFound)> FindAsync<T>(Func<CancellationToken, Task<T?>> open,
        Func<TimeSpan, CancellationToken, Task<bool>> scan, CancellationToken ct) where T : class
    {
        if (await open(ct) is { } device) return (device, null);
        bool seen = await scan(ScanCap, ct);
        if (await open(ct) is { } found) return (found, null);
        return (null, seen
            ? string.Create(CultureInfo.InvariantCulture, $"the station was not found at its address (an {ScanCap.TotalSeconds:0} s scan saw it, Windows still did not open it)")
            : string.Create(CultureInfo.InvariantCulture, $"the station was not found at its address (not seen in an {ScanCap.TotalSeconds:0} s scan)"));
    }

    /// <summary>
    /// Every advertisement for <paramref name="duration"/>: no adapter = none, the radio not on = off, the watcher stopped by
    /// Windows before the end (its error named in the log line of the caller) or throwing = failed.
    /// </summary>
    public async Task<(IReadOnlyList<(ulong Address, string Name, IReadOnlyList<byte[]> Data, short Rssi)> Heard, string Radio)> ScanAllAsync(TimeSpan duration, CancellationToken ct)
    {
        var adapter = await BluetoothAdapter.GetDefaultAsync().AsTask(ct);
        if (adapter is null || !adapter.IsLowEnergySupported) return ([], "none");
        var radio = await adapter.GetRadioAsync().AsTask(ct);
        if (radio is null) return ([], "none");
        if (radio.State != Windows.Devices.Radios.RadioState.On) return ([], "off");
        var heard = new System.Collections.Concurrent.ConcurrentQueue<(ulong, string, IReadOnlyList<byte[]>, short)>();
        var stopped = new TaskCompletionSource<BluetoothError>(TaskCreationOptions.RunContinuationsAsynchronously);
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
        {
            var data = args.Advertisement.ManufacturerData.Select(m =>
            {
                var bytes = new byte[m.Data.Length];
                using (var r = DataReader.FromBuffer(m.Data)) r.ReadBytes(bytes);
                return bytes;
            }).ToArray();
            heard.Enqueue((args.BluetoothAddress, args.Advertisement.LocalName ?? "", data, args.RawSignalStrengthInDBm));
        }
        void OnStopped(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementWatcherStoppedEventArgs args) => stopped.TrySetResult(args.Error);
        watcher.Received += OnReceived;
        watcher.Stopped += OnStopped;
        try
        {
            watcher.Start();
            var early = await Task.WhenAny(stopped.Task, Task.Delay(duration, ct));
            if (early == stopped.Task)
                return ([], await stopped.Task == BluetoothError.RadioNotAvailable ? "off" : "failed");
            return ([.. heard], "on");
        }
        finally
        {
            watcher.Received -= OnReceived;
            watcher.Stopped -= OnStopped;
            watcher.Stop();
        }
    }

    /// <summary>True as soon as the address advertises; false at the cap or when Windows stops the scan (radio off).</summary>
    private static async Task<bool> ScanAsync(ulong address, TimeSpan cap, CancellationToken ct)
    {
        var seen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
        {
            if (args.BluetoothAddress == address) seen.TrySetResult(true);
        }
        void OnStopped(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementWatcherStoppedEventArgs args) => seen.TrySetResult(false);
        watcher.Received += OnReceived;
        watcher.Stopped += OnStopped;
        try
        {
            watcher.Start();
            return await seen.Task.WaitAsync(cap, ct);
        }
        catch (TimeoutException)
        {
            return false;
        }
        finally
        {
            watcher.Received -= OnReceived;
            watcher.Stopped -= OnStopped;
            watcher.Stop();
        }
    }
}
