using BluettiWatcher.Install;
using BluettiWatcher.Install.Windows;
using BluettiWatcher.Io;

namespace BluettiWatcher.Update;

/// <summary>What an update run needs of Windows.</summary>
/// <param name="Tasks">The Task Scheduler.</param>
/// <param name="Install">Runs the release's exe with the arguments and hands over each line it says; its exit code, null when it was ended at its limit.</param>
/// <param name="Uptime">The time since Windows started, sleep included.</param>
/// <param name="Time">The wall clock.</param>
/// <param name="UserSid">The user the temporary task runs as.</param>
/// <param name="Access">The access list of the temporary task.</param>
internal sealed record UpdateRunPorts(IScheduledTasks Tasks, Func<IReadOnlyList<string>, Action<string>, Task<int?>> Install, Func<TimeSpan> Uptime, TimeProvider Time, string UserSid, Func<string> Access)
{
    /// <summary>The last resort: the installer ends itself before (<see cref="InstallOptions.Limit"/>).</summary>
    internal static readonly TimeSpan InstallLimit = TimeSpan.FromMinutes(4);

    public string TemporaryTask { get; init; } = UpdateInstaller.TemporaryTask;

    /// <summary>Told before each change of a file, so that a test can end the process there.</summary>
    public Action<string>? BeforeStep { get; init; }

    /// <summary>Windows itself, for the current user; the installer is the exe of the unpacked release.</summary>
    public static UpdateRunPorts OfUser(UpdateRunPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        string user = CurrentUser.Sid();
        return new UpdateRunPorts(new WindowsScheduledTasks(),
            (arguments, say) => InstallerProcess.RunAsync(paths.Exe, arguments, paths.Install.Data, say, InstallLimit),
            BootClock.SinceBoot, TimeProvider.System, user, () => TaskAccess.FullControl(user));
    }
}
