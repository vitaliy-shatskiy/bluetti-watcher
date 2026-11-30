namespace BluettiWatcher.Io;

/// <summary>
/// One reading source (design.md §4 Reading sources): its id (lower case, fixed in code, the switch's and the reading's
/// name), its place in the polling order, whether its switch is on, why it cannot poll now (null when it can) and its
/// reader. <see cref="FallbackReader"/> walks the enabled modules with no problem in order. A new source is one more
/// entry in <see cref="List"/>, the one place the list is built (called from Program.cs).
/// </summary>
internal sealed class SourceModule(string id, int order, Func<bool> enabled, Func<(string Code, string Text)?> problem, IStationReader reader)
{
    public const string BluetoothId = "bluetooth";
    public const string CloudId = "cloud";

    public string Id { get; } = id;
    public int Order { get; } = order;
    public IStationReader Reader { get; } = reader;

    /// <summary>The switch: on the page, or the config's old single choice when the page saved none.</summary>
    public bool Enabled() => enabled();

    /// <summary>Why it cannot poll now ({ code, text }); null when it can. A source switched on with a problem is skipped.</summary>
    public (string Code, string Text)? Problem() => problem();

    /// <summary>
    /// The service's sources in polling order: Bluetooth, then the BLUETTI cloud. <paramref name="cloudStatus"/> is the
    /// cloud reader's state (<see cref="BluettiCloudReader.AccountStatus"/>), <paramref name="noDevice"/> its last device list's
    /// "no device of this model" (<see cref="BluettiCloudReader.NoDevice"/>).
    /// </summary>
    public static IReadOnlyList<SourceModule> List(StationConfig config, IStationReader bluetooth, IStationReader cloud, Func<CloudStatus> cloudStatus, Func<string?>? noDevice = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(cloudStatus);
        return
        [
            new(BluetoothId, 1, () => config.BluetoothOn, () => BluetoothProblem(config), bluetooth),
            new(CloudId, 2, () => config.CloudOn, () => CloudProblem(config, cloudStatus(), noDevice?.Invoke()), cloud),
        ];
    }

    /// <summary>
    /// The first run waits for the setup card (design.md §4 First-run setup): no source can poll and one of them names a
    /// cloud account with no device of the model looked for. Nothing is read then, so no miss and no silence is counted.
    /// </summary>
    public static bool NeedsSetup(IReadOnlyList<SourceModule> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var on = sources.Where(m => m.Enabled()).Select(m => m.Problem()).ToList();
        return on.Any(p => p is { Code: PageCodes.SourceNoDevice }) && on.All(p => p is not null);
    }

    /// <summary>No station chosen, or one chosen with no address, or an address Bluetooth cannot use, or a model it does not read.</summary>
    private static (string Code, string Text)? BluetoothProblem(StationConfig config)
    {
        if (config.MacProblem is { } noMac) return (config.StationUnset ? PageCodes.SourceNoStation : PageCodes.SourceNoAddress, noMac);
        if (config.BluetoothReadProblem is { } cannot) return (PageCodes.SourceNotReadable, cannot);
        return null;
    }

    /// <summary>
    /// Signed out or the sign-in refused: the cloud state's own code and reason. A first run (no station named) whose
    /// account held no device of the default model: no-device. A failed read is no problem: the next poll tries again.
    /// </summary>
    private static (string Code, string Text)? CloudProblem(StationConfig config, CloudStatus status, string? noDevice)
    {
        if (status.State is "signed-out" or "sign-in-needed") return (status.State, status.Detail);
        if (config.StationUnset && noDevice is { } why) return (PageCodes.SourceNoDevice, why);
        return null;
    }
}
