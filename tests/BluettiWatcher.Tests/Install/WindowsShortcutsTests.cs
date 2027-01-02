using System.ComponentModel;
using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>The seam: the order of the COM methods and the property store show only against the real shell link.</summary>
[Trait("Category", "Integration")]
public sealed class WindowsShortcutsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("bluetti-shortcut-test-").FullName;
    private readonly WindowsShortcuts _shortcuts = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void A_shortcut_is_written_and_read_back_whole_and_replaced()
    {
        string path = Path.Combine(_dir, "Станція.lnk");
        string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var full = new Shortcut(Environment.ProcessPath!, "--app=http://127.0.0.1:18940/ \"a b\"", "Bluetti Watcher dashboard", Path.Combine(system, "shell32.dll"), 13, "BluettiWatcherTest");
        Assert.Null(_shortcuts.Read(path));
        _shortcuts.Write(path, full);
        Assert.Equal(full, _shortcuts.Read(path));

        // nothing of the replaced file stays, its app id included; a target that is not there is kept as written
        var plain = new Shortcut(@"C:\BluettiWatcherTest\gone.exe");
        _shortcuts.Write(path, plain);
        Assert.Equal(plain, _shortcuts.Read(path));
    }

    [Fact]
    public void A_shortcut_that_cannot_be_written_is_named()
    {
        string path = Path.Combine(_dir, "no-folder", "x.lnk");
        var refused = Assert.Throws<Win32Exception>(() => _shortcuts.Write(path, new Shortcut(Environment.ProcessPath!)));
        Assert.StartsWith($"could not write the shortcut {path}: ", refused.Message, StringComparison.Ordinal);
    }
}
