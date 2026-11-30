using System.Globalization;
using System.Threading.Channels;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace BluettiWatcher.Io.Ble;

internal sealed class WinRtBleLink(BluetoothLEDevice device) : IBleLink
{
    private readonly Channel<byte[]> _notes = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly List<GattDeviceService> _services = [];
    private GattCharacteristic? _notify;
    private GattCharacteristic? _write;
    private bool _watching;

    public ChannelReader<byte[]> Notifications => _notes.Reader;

    /// <summary>Null when subscribed, otherwise the status. The handler goes on first so no early notification is lost.</summary>
    private async Task<string?> SubscribeAsync(GattCharacteristic notify, CancellationToken ct)
    {
        bool subscribed = false;
        notify.ValueChanged += OnValueChanged;
        try
        {
            var sub = await notify.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(ct);
            subscribed = sub == GattCommunicationStatus.Success;
            return subscribed ? null : sub.ToString();
        }
        finally
        {
            if (!subscribed) notify.ValueChanged -= OnValueChanged;
        }
    }

    /// <summary>Null when the link is ready; otherwise why not.</summary>
    internal async Task<string?> InitAsync(int attempts, Action<string> stage, CancellationToken ct)
    {
        var found = await GattDiscovery.RunAsync<GattDeviceService, GattCharacteristic>(ServicesAsync, FindAsync, SubscribeAsync, attempts, TimeSpan.FromSeconds(1), stage, ct);
        if (found is not { Notify: { } notify, Write: { } write }) return found.Failure ?? "the station has no ff01/ff02 characteristic";
        (_notify, _write) = (notify, write);
        // Windows raises Disconnected during the GATT setup above while the link goes on working: watched only from here on.
        // A link really gone by now ends as a later disconnect does, so none is lost.
        device.ConnectionStatusChanged += OnConnectionStatusChanged;
        _watching = true;
        EndIfDisconnected();
        return null;
    }

    /// <summary>Every service either lookup returns is kept and disposed with the link.</summary>
    private async Task<(GattCommunicationStatus Status, byte? ProtocolError, IReadOnlyList<GattDeviceService> Services)> ServicesAsync(BluetoothCacheMode mode, CancellationToken ct)
    {
        var r = await device.GetGattServicesAsync(mode).AsTask(ct);
        _services.AddRange(r.Services);
        return (r.Status, r.ProtocolError, r.Services is { } list ? [.. list] : []);
    }

    private static async Task<GattCharacteristic?> FindAsync(GattDeviceService service, Guid uuid, BluetoothCacheMode mode, CancellationToken ct)
    {
        var r = await service.GetCharacteristicsForUuidAsync(uuid, mode).AsTask(ct);
        return r.Status == GattCommunicationStatus.Success && r.Characteristics.Count > 0 ? r.Characteristics[0] : null;
    }

    public async Task WriteAsync(ReadRequest request, CancellationToken ct)
    {
        if (_write is null) throw new InvalidOperationException("the link is not open");
        using var writer = new DataWriter();
        writer.WriteBytes(request.Frame.ToArray());
        var option = _write.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Write) ? GattWriteOption.WriteWithResponse : GattWriteOption.WriteWithoutResponse;
        var result = await _write.WriteValueWithResultAsync(writer.DetachBuffer(), option).AsTask(ct);
        if (result.Status != GattCommunicationStatus.Success)
            throw new IOException(string.Create(CultureInfo.InvariantCulture, $"write of the read request: {result.Status}{(result.ProtocolError is { } pe ? $" (protocol error {pe})" : "")}"));
    }

    private void OnValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var bytes = new byte[args.CharacteristicValue.Length];
        using (var reader = DataReader.FromBuffer(args.CharacteristicValue)) reader.ReadBytes(bytes);
        _notes.Writer.TryWrite(bytes);
    }

    private void OnConnectionStatusChanged(BluetoothLEDevice sender, object args) => EndIfDisconnected();

    private void EndIfDisconnected()
    {
        if (device.ConnectionStatus == BluetoothConnectionStatus.Disconnected) _notes.Writer.TryComplete(new IOException("the station disconnected"));
    }

    /// <summary>
    /// Closes without writing anything: the subscription is not turned off (a station that is not bonded forgets it with
    /// the connection), so the only writes stay the read request and the subscription itself.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        if (_watching) device.ConnectionStatusChanged -= OnConnectionStatusChanged;
        if (_notify is not null) _notify.ValueChanged -= OnValueChanged;
        _notes.Writer.TryComplete();
        foreach (var s in _services) s.Dispose();
        device.Dispose();
        return ValueTask.CompletedTask;
    }
}
