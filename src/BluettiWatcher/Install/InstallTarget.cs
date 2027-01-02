using BluettiWatcher.Install.Windows;
using BluettiWatcher.Update;

namespace BluettiWatcher.Install;

/// <summary>
/// What is installed where: the exe that runs (<c>bin\BluettiWatcher.exe</c> of a release folder, whose siblings are
/// installed with it), the installation, its logon task and its user.
/// </summary>
internal sealed record InstallTarget(InstallPaths Paths, string ExePath, string Task, string UserSid)
{
    public string ReleaseBin => Path.GetDirectoryName(ExePath) ?? ExePath;
    public string ReleasePowerMode => Path.Combine(Path.GetDirectoryName(ReleaseBin) ?? ReleaseBin, "power-mode");

    /// <summary>The installation of the current user, from the release the running exe lies in.</summary>
    public static InstallTarget OfUser() =>
        new(InstallPaths.OfUser(), Environment.ProcessPath ?? throw new InvalidOperationException("the path of this program is not known"), UpdateInstaller.MainTask, CurrentUser.Sid());
}
