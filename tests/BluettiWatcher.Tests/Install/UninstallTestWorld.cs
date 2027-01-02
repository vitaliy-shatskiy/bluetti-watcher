using System.Globalization;
using System.Security;
using BluettiWatcher.Install;
using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>An installation in a temp folder; the tasks, the processes, the service and the power-mode command are fakes that say what was asked, in order.</summary>
internal sealed class UninstallTestWorld : IDisposable
{
    public const string LogonTaskName = "BluettiWatcherTest-logon";
    public const string UpdateTaskName = "BluettiWatcherTest-update";
    public const string BrokerTask = "BluettiWatcherTest-broker";
    public const string EndTask = "BluettiWatcherTestEnd";
    public const string WakeTaskName = "BluettiWatcherTestWake";
    private const string Sid = "S-1-5-21-1-2-3-1001";

    public string Root { get; } = RealPath.Of(Directory.CreateTempSubdirectory("bluetti-uninstall-test-").FullName);
    public InstallPaths Paths { get; }
    public FakeScheduledTasks Tasks { get; } = new();
    public FakeFolderProcesses Processes { get; } = new();
    /// <summary>Every change asked for, in order.</summary>
    public List<string> Calls { get; } = [];
    public StringWriter Output { get; } = new(CultureInfo.InvariantCulture);
    public StringWriter Error { get; } = new(CultureInfo.InvariantCulture);
    public UninstallWorld World { get; set; }
    /// <summary>What the service answers to the mode Normal; null = it is on.</summary>
    public Func<string?> Service { get; set; } = () => null;
    /// <summary>What power-mode off answers; null = done.</summary>
    public string? Off { get; set; }

    /// <summary>What the removal of the wake task answers; null = removed.</summary>
    public string? Wake { get; set; }
    /// <summary>Each shortcut that stays, with the reason.</summary>
    public IReadOnlyList<(string Path, string Why)> Shortcuts { get; set; } = [];

    public string FlagFolder => Path.Combine(Root, "shared", "BluettiWatcher");

    public UninstallTestWorld()
    {
        string home = Path.Combine(Root, "home");
        Directory.CreateDirectory(home);
        Paths = new InstallPaths(Path.Combine(home, "bluetti-watcher"));
        Tasks.Before = Calls.Add;
        World = new UninstallWorld
        {
            Paths = Paths,
            Home = home,
            FlagFolder = FlagFolder,
            Process = Path.Combine(Root, "temp", InstallPaths.ExeName),
            UserSid = Sid,
            SessionUser = () => Sid,
            MayChange = sddl => TaskAccess.HasFullControl(sddl, new HashSet<string>([Sid], StringComparer.Ordinal)),
            LogonTask = LogonTaskName,
            UpdateTask = UpdateTaskName,
            BrokerTask = BrokerTask,
            BrokerFolder = Path.Combine(Root, "broker"),
            Tasks = Tasks,
            Processes = new SaidProcesses(Processes, Calls),
            ServiceToNormal = (port, _) => Say($"normal on {port.ToString(CultureInfo.InvariantCulture)}", Service()),
            PowerModeOff = (_, _) => Say("power-mode off", Off),
            IsWakeTask = xml => WakeTask.ForeignProblem(xml, Sid) is null,
            RemoveWake = name => { Calls.Add($"wake {name}"); if (Wake is null) Tasks.Delete(name); return Wake; },
            RemoveShortcuts = () => { Calls.Add($"shortcuts, bin {(Directory.Exists(Paths.Bin) ? "there" : "gone")}"); return Shortcuts; },
            Delay = (_, _) => Task.CompletedTask,
        };
    }

    private Task<string?> Say(string call, string? answer)
    {
        Calls.Add(call);
        return Task.FromResult(answer);
    }

    /// <summary>A whole installation with its service running: the files of the program and of the user, and the tasks.</summary>
    public UninstallTestWorld Installed(string config = """{"wakeTaskName":"BluettiWatcherTestWake","powerMode":{"taskPrefix":"BluettiWatcherTest"}}""")
    {
        foreach (string file in new[] { Paths.Exe, Paths.ServiceExe, Path.Combine(Paths.Previous, "x.exe"), Path.Combine(Paths.Staging, "sub", "y.exe"), Path.Combine(Paths.PowerMode, "power-mode.ps1"), Paths.DisabledTaskMarker, Paths.LockFile, Path.Combine(Paths.Data, "update", "2.3.0", "x.zip"), Path.Combine(Paths.Data, "update.log") })
            Put(file, "program");
        foreach (string name in new[] { "modes.json", "station.db", "cloud-token.json", "service.log" }) Put(Path.Combine(Paths.Data, name), $"the user's {name}");
        Put(Paths.Config, config);
        Put(Path.Combine(FlagFolder, "power-mode.json"), "{}");
        Tasks.Put(LogonTaskName, TaskOf(Paths.ServiceExe, "--port 18999", ScheduledTaskState.Running));
        Tasks.Put(WakeTaskName, WakeOf(WakeTask.Xml(Sid)));
        Processes.Running.Add(new FolderProcess(7, Paths.ServiceExe));
        return this;
    }

    public static ScheduledTaskInfo WakeOf(string xml) => new(xml, "D:", ScheduledTaskState.Disabled, Enabled: false);

    /// <summary>The wake task with administrator rights, as the installer never registers it.</summary>
    public static ScheduledTaskInfo ForeignWake { get; } = WakeOf(WakeTask.Xml(Sid).Replace("LeastPrivilege", "HighestAvailable", StringComparison.Ordinal));

    /// <summary>A registered task that runs the program.</summary>
    public static ScheduledTaskInfo TaskOf(string command, string arguments, ScheduledTaskState state = ScheduledTaskState.Ready) =>
        new($"""<Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Actions><Exec><Command>{SecurityElement.Escape(command)}</Command><Arguments>{SecurityElement.Escape(arguments)}</Arguments></Exec></Actions></Task>""", TaskAccess.FullControl(Sid), state, true);

    /// <summary>The path with {0} as the test's own folder.</summary>
    public string Here(string? path) => path?.Replace("{0}", Root, StringComparison.Ordinal) ?? "";

    public static void Put(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    public Task<int> RunAsync(bool deleteData = false) => RunAsync(new UninstallOptions(deleteData));

    public Task<int> RunAsync(UninstallOptions options) => new Uninstaller(World, Output, Error).RunAsync(options, TestContext.Current.CancellationToken);

    /// <summary>Every file and folder below the root, a file with its bytes.</summary>
    public IReadOnlyList<string> Tree() =>
        [.. Directory.EnumerateFileSystemEntries(Root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(e => Path.GetRelativePath(Root, e) + (File.Exists(e) ? " = " + Convert.ToHexString(File.ReadAllBytes(e)) : ""))];

    public void Dispose()
    {
        Output.Dispose();
        Error.Dispose();
        Assert.Empty(UninstallFiles.Delete(Root));
    }

    private sealed class SaidProcesses(FakeFolderProcesses processes, List<string> calls) : IFolderProcesses
    {
        public IReadOnlyList<FolderProcess> List(string folder) => processes.List(folder);

        public void Kill(string folder)
        {
            string call = $"end {Path.GetFileName(folder)}";
            if (calls.Count == 0 || !string.Equals(calls[^1], call, StringComparison.Ordinal)) calls.Add(call);
            processes.Kill(folder);
        }
    }
}
