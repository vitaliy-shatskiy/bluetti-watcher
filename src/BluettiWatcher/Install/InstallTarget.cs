namespace BluettiWatcher.Install;

/// <summary>
/// What is installed where: the exe that runs (<c>bin\BluettiWatcher.exe</c> of a release folder, whose siblings are
/// installed with it), the installation, its logon task and its user.
/// </summary>
internal sealed record InstallTarget(InstallPaths Paths, string ExePath, string Task, string UserSid)
{
    public string ReleaseBin => Path.GetDirectoryName(ExePath) ?? ExePath;
    public string ReleasePowerMode => Path.Combine(Path.GetDirectoryName(ReleaseBin) ?? ReleaseBin, "power-mode");
}
