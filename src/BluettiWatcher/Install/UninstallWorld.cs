using BluettiWatcher.Install.Windows;
using BluettiWatcher.Io;
using BluettiWatcher.Modes.Broker;
using BluettiWatcher.PowerMode;
using BluettiWatcher.Update;

namespace BluettiWatcher.Install;

/// <summary>What an uninstall touches: the folders, the task names and the Windows operations. A test passes its own.</summary>
internal sealed record UninstallWorld
{
    public const string DataFolderName = "bluetti-watcher";
    public const string FlagFolderName = "BluettiWatcher";

    public required InstallPaths Paths { get; init; }
    /// <summary>The folder the data directory must lie in, under its own name: nothing is deleted when it does not.</summary>
    public required string Home { get; init; }
    /// <summary>The folder of the default power-mode flag (%ProgramData%\BluettiWatcher).</summary>
    public required string FlagFolder { get; init; }
    /// <summary>The exe of this run: it must not lie in what is deleted.</summary>
    public required string Process { get; init; }
    /// <summary>The SID this run has.</summary>
    public required string UserSid { get; init; }
    /// <summary>The SID of the user signed in to this desktop; null when there is none.</summary>
    public required Func<string?> SessionUser { get; init; }
    /// <summary>Whether this process may change a task with that access list.</summary>
    public required Func<string, bool> MayChange { get; init; }
    public required string LogonTask { get; init; }
    public required string UpdateTask { get; init; }
    public required string BrokerTask { get; init; }
    public required string BrokerFolder { get; init; }
    public required IScheduledTasks Tasks { get; init; }
    public required IFolderProcesses Processes { get; init; }
    /// <summary>Asks the running service on that port for the mode Normal; null = it is on, else why not.</summary>
    public required Func<int, CancellationToken, Task<string?>> ServiceToNormal { get; init; }
    /// <summary>The <c>power-mode off</c> command; null = done, or nothing to do, else why not.</summary>
    public required Func<StationConfig, CancellationToken, Task<string?>> PowerModeOff { get; init; }
    /// <summary>Whether the XML of a registered task is that of our wake task.</summary>
    public required Func<string, bool> IsWakeTask { get; init; }
    /// <summary>Removes the wake task of that name; null = gone, else why not.</summary>
    public required Func<string, string?> RemoveWake { get; init; }
    /// <summary>Removes our shortcuts; returns each that could not be deleted, with the reason.</summary>
    public required Func<IReadOnlyList<(string Path, string Why)>> RemoveShortcuts { get; init; }
    public required Func<TimeSpan, CancellationToken, Task> Delay { get; init; }

    /// <summary>The installation of the current user.</summary>
    public static UninstallWorld OfUser()
    {
        var tasks = new WindowsScheduledTasks();
        var modes = new UninstallModes(Ask, new InProcessPowerMode(), Task.Delay);
        string sid = CurrentUser.Sid();
        return new UninstallWorld
        {
            Paths = InstallPaths.OfUser(),
            Home = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            FlagFolder = Path.Combine(KnownFolders.ProgramData, FlagFolderName),
            Process = Environment.ProcessPath ?? AppContext.BaseDirectory,
            UserSid = sid,
            SessionUser = Windows.SessionUser.Sid,
            MayChange = TaskAccess.MayChange,
            LogonTask = UpdateInstaller.MainTask,
            UpdateTask = UpdateInstaller.TemporaryTask,
            BrokerTask = BrokerPaths.TaskName,
            BrokerFolder = BrokerPaths.Default.Root,
            Tasks = tasks,
            Processes = new WindowsFolderProcesses(),
            ServiceToNormal = modes.ServiceToNormalAsync,
            PowerModeOff = modes.OffAsync,
            IsWakeTask = xml => WakeTask.ForeignProblem(xml, sid) is null,
            RemoveWake = name => WakeTask.Remove(tasks, name, sid),
            RemoveShortcuts = () => AppShortcuts.Remove(new WindowsShortcuts()),
            Delay = Task.Delay,
        };
    }

    private static ServiceAnswer Ask(int port, string path, string? json)
    {
        using var service = new ServiceClient(port);
        return json is null ? service.Get(path) : service.Post(path, json);
    }
}
