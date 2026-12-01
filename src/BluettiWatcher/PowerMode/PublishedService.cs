namespace BluettiWatcher.PowerMode;

/// <summary>The running service's port beside its flag, for the power-mode command; withdrawn when the service stops.</summary>
internal sealed class PublishedService(StationConfig config) : IDisposable
{
    /// <summary>null = published, else the line to log.</summary>
    public string? Publish()
    {
        using var sw = Switch();
        return sw.PublishService(config.FlagFile, config.Port);
    }

    public void Dispose()
    {
        using var sw = Switch();
        sw.WithdrawService(config.FlagFile);
    }

    private PowerModeSwitch Switch() => new([.. PowerModeSwitch.ProcessEnvironment(), .. config.PowerModeEnvironment], TextWriter.Null);
}
