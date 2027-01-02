using BluettiWatcher.Tray;

namespace BluettiWatcher.Install.Windows;

/// <summary>The "Bluetti Watcher" shortcuts on the Desktop and in the Start menu, which open the page on its port.</summary>
internal static class AppShortcuts
{
    private const string FileName = "Bluetti Watcher.lnk";
    private const string AppWindow = "--app=";

    /// <summary>
    /// Writes them: a Chrome or Edge app window, else the page in the default browser; the one in the Start menu carries
    /// the app id of the notifications. With <paramref name="onlyExisting"/> only those that are there are written.
    /// Returns a line for each that could not be written; that is never fatal.
    /// </summary>
    public static IReadOnlyList<string> Write(IShortcuts shortcuts, int port, bool onlyExisting) => Write(shortcuts, port, onlyExisting, AppShortcutPlaces.OfUser());

    /// <summary>Deletes those that open the page; returns each that stayed, with the reason. One of the same name that opens something else stays, and is not returned.</summary>
    public static IReadOnlyList<(string Path, string Why)> Remove(IShortcuts shortcuts) => Remove(shortcuts, AppShortcutPlaces.OfUser(), File.Delete);

    internal static IReadOnlyList<string> Write(IShortcuts shortcuts, int port, bool onlyExisting, AppShortcutPlaces places)
    {
        string url = $"http://127.0.0.1:{port}/";
        var page = places.Browser is { } browser
            ? new Shortcut(browser, AppWindow + url, "Bluetti Watcher dashboard")
            : new Shortcut(places.Explorer, $"\"{url}\"", "Bluetti Watcher dashboard");
        var lines = new List<string>();
        WriteOne(places.Desktop, "on the Desktop", page, "");
        // Windows keeps a notification in its notification centre only for an app id that a Start-menu shortcut names.
        WriteOne(places.StartMenu, "in the Start menu", page with { AppId = Toasts.AppId }, "; the notifications stay tray balloons until an install that writes it");
        return lines;

        void WriteOne(string folder, string place, Shortcut shortcut, string effect)
        {
            try
            {
                if (folder.Length == 0) throw new InvalidOperationException("Windows names no such folder");
                string path = Path.Combine(folder, FileName);
                if (!onlyExisting || shortcuts.Read(path) is not null) shortcuts.Write(path, shortcut);
            }
            catch (Exception e) when (e is not OperationCanceledException) { lines.Add($"the shortcut {place} could not be written ({FailureText.Of(e)}){effect}"); }
        }
    }

    internal static IReadOnlyList<(string Path, string Why)> Remove(IShortcuts shortcuts, AppShortcutPlaces places, Action<string> delete)
    {
        var left = new List<(string Path, string Why)>();
        foreach (string path in new[] { places.Desktop, places.StartMenu }.Where(f => f.Length > 0).Select(f => Path.Combine(f, FileName)))
        {
            try
            {
                if (shortcuts.Read(path) is { } there && OpensThePage(there)) delete(path);
            }
            catch (Exception e) when (e is not OperationCanceledException) { left.Add((path, FailureText.Of(e))); }
        }
        return left;
    }

    /// <summary>At any port: the one it was written for may have changed since.</summary>
    private static bool OpensThePage(Shortcut shortcut) => shortcut.Arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Select(a => a.Trim('"'))
        .Select(a => a.StartsWith(AppWindow, StringComparison.Ordinal) ? a[AppWindow.Length..].Trim('"') : a)
        .Any(a => Uri.TryCreate(a, UriKind.Absolute, out var url) && url is { Scheme: "http", Host: "127.0.0.1", AbsolutePath: "/" });
}
