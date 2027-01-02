using BluettiWatcher.Install;

namespace BluettiWatcher.Update;

/// <summary>The files of an update run: the installation, and the release unpacked in <c>update\&lt;version&gt;\pkg</c> of its data directory.</summary>
internal sealed record UpdateRunPaths(InstallPaths Install, Version Version)
{
    private string Folder => Path.Combine(Install.Data, UpdateInstaller.FolderName);
    public string Package => Path.Combine(UpdatePackage.FolderOf(Folder, Version), "pkg");
    public string Exe => Path.Combine(Package, "bin", InstallPaths.ExeName);
    public string Request => Path.Combine(Folder, UpdateInstaller.RequestName);
    /// <summary>The request once a run has taken it.</summary>
    public string Running => Path.Combine(Folder, "running.json");
    public string Result => Path.Combine(Folder, UpdateInstaller.ResultName);
    public string Log => Path.Combine(Install.Data, "update.log");

    /// <summary>
    /// The paths of the release whose exe lies in <paramref name="exeFolder"/>; null when that is not the release's place under
    /// <paramref name="install"/>: from any other one this would install into one data directory and report in another.
    /// </summary>
    public static UpdateRunPaths? Find(string exeFolder, InstallPaths install)
    {
        string? release = Path.GetDirectoryName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(exeFolder))));
        if (ReleaseManifest.ReadVersion(Path.GetFileName(release)) is not { } version) return null;
        var paths = new UpdateRunPaths(install, version);
        return UpdateInstaller.Same(exeFolder, Path.Combine(paths.Package, "bin")) ? paths : null;
    }
}
