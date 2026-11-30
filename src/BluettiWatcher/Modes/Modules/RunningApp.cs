namespace BluettiWatcher.Modes.Modules;

/// <summary>A running app with a visible window: its executable name (<c>notepad.exe</c>) and the window title.</summary>
internal sealed record RunningApp(string ExeName, string Title);
