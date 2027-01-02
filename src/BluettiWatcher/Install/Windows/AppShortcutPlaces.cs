namespace BluettiWatcher.Install.Windows;

/// <summary>
/// Where the shortcuts go and what they start. A folder is "" when Windows does not know it or it does not exist;
/// <paramref name="Browser"/> is null without Chrome and Edge, and <paramref name="Explorer"/> then opens the page in the default browser.
/// </summary>
internal sealed record AppShortcutPlaces(string Desktop, string StartMenu, string? Browser, string Explorer)
{
    /// <summary>Those of the current user. The shell names the folders: a Desktop moved to OneDrive is found where it is.</summary>
    public static AppShortcutPlaces OfUser() => Of(Environment.GetFolderPath, File.Exists);

    internal static AppShortcutPlaces Of(Func<Environment.SpecialFolder, string> folder, Func<string, bool> exists)
    {
        string programs = folder(Environment.SpecialFolder.ProgramFiles), programs86 = folder(Environment.SpecialFolder.ProgramFilesX86);
        const string chrome = @"Google\Chrome\Application\chrome.exe";
        const string edge = @"Microsoft\Edge\Application\msedge.exe";
        string[] browsers =
        [
            Path.Combine(programs, chrome), Path.Combine(programs86, chrome), Path.Combine(folder(Environment.SpecialFolder.LocalApplicationData), chrome),
            Path.Combine(programs86, edge), Path.Combine(programs, edge),
        ];
        return new AppShortcutPlaces(folder(Environment.SpecialFolder.Desktop), folder(Environment.SpecialFolder.Programs),
            browsers.FirstOrDefault(exists), Path.Combine(folder(Environment.SpecialFolder.Windows), "explorer.exe"));
    }
}
