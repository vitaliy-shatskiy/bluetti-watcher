namespace BluettiWatcher.Io;

/// <summary>Replaces the running service process with a fresh one (design.md §3 Bluetooth reader, a held Bluetooth link).</summary>
internal interface IServiceRestarter
{
    /// <summary>Null when the restart is under way and this process stops; otherwise why not, and this process keeps running.</summary>
    string? Restart();
}
