namespace BluettiWatcher.Io;

internal interface IFlagReader
{
    /// <summary>null = the flag cannot be trusted (unreadable).</summary>
    PowerModeFlag? Read(DateTimeOffset now);
}
