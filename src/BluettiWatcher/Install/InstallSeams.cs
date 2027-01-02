using BluettiWatcher.Install.Windows;
using BluettiWatcher.Io;

namespace BluettiWatcher.Install;

/// <summary>Everything an installation asks or changes; a test passes its own.</summary>
/// <param name="Tasks">The Task Scheduler.</param>
/// <param name="Processes">The processes of a folder.</param>
/// <param name="Ports">Who listens on a port.</param>
/// <param name="Files">The changes on the disk.</param>
/// <param name="Time">The clock of every wait.</param>
/// <param name="AccessList">The access list to register the logon task with, for a user's SID.</param>
/// <param name="GrantAccess">Gives the user (the SID) full control of a task; null when done, else why not.</param>
/// <param name="RegisterWake">Registers the wake task of that name for the user (the SID); null when done, else why not.</param>
/// <param name="WriteShortcuts">Writes the shortcuts to the page on a port, or only those that exist; a line for each that failed.</param>
/// <param name="Answers">Whether the service answers on a port now.</param>
/// <param name="VersionOf">The version an exe carries; null when it carries none or is not there.</param>
/// <param name="UpdateAppsEntry">Puts the version into the Apps entry, when there is one, and the exe beside its uninstaller; null when done, else why not.</param>
/// <param name="MayChange">Whether this process may change a task with that access list.</param>
/// <param name="SessionUser">The SID of the user signed in to this desktop; null when there is none.</param>
/// <param name="RemoveShortcuts">Removes our shortcuts; returns each that could not be deleted, with the reason.</param>
internal sealed record InstallSeams(
    IScheduledTasks Tasks,
    IFolderProcesses Processes,
    IPortOwner Ports,
    IInstallFiles Files,
    TimeProvider Time,
    Func<string, string> AccessList,
    Func<string, string, string?> GrantAccess,
    Func<string, string, string?> RegisterWake,
    Func<int, bool, IReadOnlyList<string>> WriteShortcuts,
    Func<int, Task<bool>> Answers,
    Func<string, Version?> VersionOf,
    Func<Version, string, string?> UpdateAppsEntry,
    Func<string, bool> MayChange,
    Func<string?> SessionUser,
    Func<IReadOnlyList<(string Path, string Why)>> RemoveShortcuts)
{
    /// <summary>Windows itself, for the current user.</summary>
    public static InstallSeams OfUser()
    {
        var tasks = new WindowsScheduledTasks();
        var shortcuts = new WindowsShortcuts();
        var files = new InstallFiles();
        return new InstallSeams(
            tasks,
            new WindowsFolderProcesses(),
            new WindowsPortOwner(),
            files,
            TimeProvider.System,
            TaskAccess.FullControl,
            (task, userSid) => TaskAccess.Grant(tasks, task, userSid),
            (task, userSid) => WakeTask.Register(tasks, task, userSid),
            (port, onlyExisting) => AppShortcuts.Write(shortcuts, port, onlyExisting),
            HealthProbe.AnswersAsync,
            ExeVersion.Of,
            (version, exe) => AppsEntry.Update(AppsEntry.KeyPath, version, exe, files),
            TaskAccess.MayChange,
            Windows.SessionUser.Sid,
            () => AppShortcuts.Remove(shortcuts));
    }
}
