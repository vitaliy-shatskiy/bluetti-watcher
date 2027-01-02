using System.Diagnostics;
using System.Security.Principal;
using BluettiWatcher.Install.Windows;
using BluettiWatcher.Update;

namespace BluettiWatcher.Install;

/// <summary>The command <c>--install</c>; its answer is one of <see cref="InstallExit"/>.</summary>
internal static class InstallRun
{
    /// <summary>Installs the release the running exe lies in for the user it runs as, elevated or not.</summary>
    public static Task<int> RunAsync(InstallOptions options, TextWriter output, TextWriter error)
    {
        using var user = WindowsIdentity.GetCurrent();
        string sid = user.User?.Value ?? throw new InvalidOperationException("the user of this process has no SID");
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("the path of this program is not known");
        var tasks = new WindowsScheduledTasks();
        var shortcuts = new WindowsShortcuts();
        var seams = new InstallSeams(
            tasks,
            new WindowsFolderProcesses(),
            new WindowsPortOwner(),
            new InstallFiles(),
            TimeProvider.System,
            TaskAccess.FullControl,
            (task, userSid) => TaskAccess.Grant(tasks, task, userSid),
            (task, userSid) => WakeTask.Register(tasks, task, userSid),
            (port, onlyExisting) => AppShortcuts.Write(shortcuts, port, onlyExisting),
            HealthProbe.AnswersAsync,
            VersionOf,
            version => AppsEntry.SetVersion(AppsEntry.KeyPath, version));
        return new Installer(new InstallTarget(InstallPaths.OfUser(), exe, UpdateInstaller.MainTask, sid), seams, options, output, error).RunAsync();
    }

    /// <summary>The file version as a release names it; null when there is no such file or it carries none.</summary>
    internal static Version? VersionOf(string exe)
    {
        if (!File.Exists(exe)) return null;
        var v = FileVersionInfo.GetVersionInfo(exe);
        return v.FileMajorPart + v.FileMinorPart + v.FileBuildPart == 0 ? null : new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart);
    }
}
