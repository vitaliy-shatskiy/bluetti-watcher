using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>Shortcuts in memory, by path; <see cref="Before"/> lets a test refuse a write.</summary>
internal sealed class FakeShortcuts : IShortcuts
{
    public Dictionary<string, Shortcut> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Action<string>? Before { get; set; }

    public void Write(string path, Shortcut shortcut)
    {
        Before?.Invoke(path);
        Files[path] = shortcut;
    }

    public Shortcut? Read(string path) => Files.GetValueOrDefault(path);
}
