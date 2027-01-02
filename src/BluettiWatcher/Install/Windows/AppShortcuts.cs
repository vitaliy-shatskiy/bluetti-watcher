namespace BluettiWatcher.Install.Windows;

/// <summary>The "Bluetti Watcher" shortcuts on the Desktop and in the Start menu, which open the page on its port.</summary>
internal static class AppShortcuts
{
    /// <summary>
    /// Writes them: a Chrome or Edge app window, else the page in the default browser; the one in the Start menu carries
    /// the app id of the notifications. With <paramref name="onlyExisting"/> only those that are there are written.
    /// Returns a line for each that could not be written; that is never fatal.
    /// </summary>
    public static IReadOnlyList<string> Write(IShortcuts shortcuts, int port, bool onlyExisting) => throw new NotSupportedException();

    /// <summary>Deletes those that are ours; returns a line for each that stays.</summary>
    public static IReadOnlyList<string> Remove(IShortcuts shortcuts) => throw new NotSupportedException();
}
