namespace BluettiWatcher.Install;

/// <summary>The files and folders of an installation under its data directory (%LOCALAPPDATA%\bluetti-watcher).</summary>
internal sealed record InstallPaths(string Data)
{
    public const string ExeName = "BluettiWatcher.exe";
    /// <summary>The same exe with the Windows GUI subsystem: what the logon task starts, so no console window opens.</summary>
    public const string ServiceExeName = "BluettiWatcherService.exe";
    /// <summary>In a bin that has not passed the health check; the last version that passed is then in <see cref="Previous"/>.</summary>
    public const string UnverifiedName = ".unverified";

    public string Bin => Path.Combine(Data, "bin");
    /// <summary>Beside bin, on one volume with it: the swap is two renames.</summary>
    public string Staging => Path.Combine(Data, "bin.new");
    public string Previous => Path.Combine(Data, "bin.old");
    public string Exe => Path.Combine(Bin, ExeName);
    public string ServiceExe => Path.Combine(Bin, ServiceExeName);
    /// <summary>There while an install holds the logon task disabled: the next run enables it again.</summary>
    public string DisabledTaskMarker => Path.Combine(Data, "installer-disabled-task");
    /// <summary>Held open, unshared, by the one install, update or uninstall at work.</summary>
    public string LockFile => Path.Combine(Data, "install.lock");
    public string Config => Path.Combine(Data, "config.json");
    public string PowerMode => Path.Combine(Data, "power-mode");

    /// <summary>The installation of the current user.</summary>
    public static InstallPaths OfUser() => new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "bluetti-watcher"));
}
