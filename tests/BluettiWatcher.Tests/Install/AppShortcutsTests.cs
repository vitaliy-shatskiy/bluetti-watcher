using System.ComponentModel;
using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>The shortcuts to the page: where they go, what they start, and which of them are removed.</summary>
public sealed class AppShortcutsTests
{
    private const string Desktop = @"D:\OneDrive\Desktop";
    private const string Menu = @"D:\Menu\Programs";
    private const string DesktopLink = Desktop + @"\Bluetti Watcher.lnk";
    private const string MenuLink = Menu + @"\Bluetti Watcher.lnk";
    private static readonly AppShortcutPlaces Places = new(Desktop, Menu, @"C:\chrome.exe", @"C:\Windows\explorer.exe");

    private readonly FakeShortcuts _shortcuts = new();

    private IReadOnlyList<string> Write(bool onlyExisting = false, AppShortcutPlaces? places = null) => AppShortcuts.Write(_shortcuts, 18941, onlyExisting, places ?? Places);

    private IReadOnlyList<string> Remove(AppShortcutPlaces? places = null) => AppShortcuts.Remove(_shortcuts, places ?? Places, path => _shortcuts.Files.Remove(path));

    [Fact]
    public void Both_open_the_page_in_an_app_window_and_the_start_menu_one_carries_the_app_id()
    {
        Assert.Empty(Write());
        var page = new Shortcut(@"C:\chrome.exe", "--app=http://127.0.0.1:18941/", "Bluetti Watcher dashboard");
        Assert.Equal(page, _shortcuts.Files[DesktopLink]);
        Assert.Equal(page with { AppId = "BluettiWatcher" }, _shortcuts.Files[MenuLink]);
    }

    [Fact]
    public void Without_chrome_and_edge_the_page_opens_in_the_default_browser()
    {
        Assert.Empty(Write(places: Places with { Browser = null }));
        Assert.Equal(new Shortcut(@"C:\Windows\explorer.exe", "\"http://127.0.0.1:18941/\"", "Bluetti Watcher dashboard", AppId: "BluettiWatcher"), _shortcuts.Files[MenuLink]);
    }

    [Fact]
    public void Only_existing_ones_are_written_when_asked()
    {
        _shortcuts.Files[DesktopLink] = new Shortcut(@"C:\old.exe");
        Assert.Empty(Write(onlyExisting: true));
        Assert.Equal(@"C:\chrome.exe", Assert.Single(_shortcuts.Files).Value.Target);
    }

    [Fact]
    public void One_that_cannot_be_written_is_named_and_the_other_is_written()
    {
        _shortcuts.Before = path => { if (path == MenuLink) throw new Win32Exception(5, "denied"); };
        Assert.Equal("the shortcut in the Start menu could not be written (denied); the notifications stay tray balloons until an install that writes it", Assert.Single(Write()));
        Assert.Equal([DesktopLink], _shortcuts.Files.Keys);
        _shortcuts.Files.Clear();
        _shortcuts.Before = null;
        Assert.Equal("the shortcut on the Desktop could not be written (Windows names no such folder)", Assert.Single(Write(places: Places with { Desktop = "" })));
        Assert.Equal([MenuLink], _shortcuts.Files.Keys);
    }

    [Theory]
    [InlineData("--app=http://127.0.0.1:18941/", true)]
    [InlineData("--app=http://127.0.0.1:18940/", true)]   // written for an earlier port
    [InlineData("--profile-directory=Default --app=\"http://127.0.0.1:18940/\"", true)]
    [InlineData("\"http://127.0.0.1:18940/\"", true)]
    [InlineData("--app=https://example.org/", false)]
    [InlineData("--app=http://127.0.0.1.example.org/", false)]
    [InlineData("--app=http://127.0.0.1:3000/grafana", false)]
    [InlineData("", false)]
    public void Only_a_shortcut_that_opens_the_page_is_removed(string arguments, bool ours)
    {
        _shortcuts.Files[DesktopLink] = new Shortcut(@"C:\chrome.exe", arguments);
        Assert.Empty(Remove());
        Assert.Equal(!ours, _shortcuts.Files.ContainsKey(DesktopLink));
    }

    [Fact]
    public void What_was_written_is_removed_and_a_second_time_has_nothing_to_do()
    {
        Write();
        Assert.Empty(Remove());
        Assert.Empty(_shortcuts.Files);
        Assert.Empty(Remove(Places with { Desktop = "" }));
    }

    [Fact]
    public void One_that_cannot_be_deleted_is_named()
    {
        Write();
        Assert.Equal([$"the shortcut {DesktopLink} was not removed (held)", $"the shortcut {MenuLink} was not removed (held)"],
            AppShortcuts.Remove(_shortcuts, Places, _ => throw new IOException("held")));
    }

    [Theory]
    [InlineData(@"D:\Pf\Google\Chrome\Application\chrome.exe", @"D:\Local\Google\Chrome\Application\chrome.exe")]
    [InlineData(@"D:\Local\Google\Chrome\Application\chrome.exe", @"D:\Pf86\Microsoft\Edge\Application\msedge.exe")]
    [InlineData(@"D:\Pf86\Microsoft\Edge\Application\msedge.exe", null)]
    [InlineData(null, null)]
    public void The_folders_are_the_shells_and_chrome_goes_before_edge(string? first, string? other)
    {
        var places = AppShortcutPlaces.Of(f => f switch
        {
            Environment.SpecialFolder.Desktop => Desktop,
            Environment.SpecialFolder.Programs => Menu,
            Environment.SpecialFolder.ProgramFiles => @"D:\Pf",
            Environment.SpecialFolder.ProgramFilesX86 => @"D:\Pf86",
            Environment.SpecialFolder.LocalApplicationData => @"D:\Local",
            Environment.SpecialFolder.Windows => @"D:\Win",
            _ => throw new ArgumentOutOfRangeException(nameof(f)),
        }, path => path == first || path == other);
        Assert.Equal(new AppShortcutPlaces(Desktop, Menu, first, @"D:\Win\explorer.exe"), places);
    }
}
