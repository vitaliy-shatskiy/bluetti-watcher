using System.Globalization;
using System.Security;
using BluettiWatcher.Install;
using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>An installation in a temp folder; the tasks, the processes, the service and the power-mode command are fakes that say what was asked, in order.</summary>
internal sealed class UninstallTestWorld : IDisposable
{
    public const string LogonTask = "BluettiWatcherTest-logon";
    public const string UpdateTask = "BluettiWatcherTest-update";
    public const string BrokerTask = "BluettiWatcherTest-broker";
    public const string EndTask = "BluettiWatcherTestEnd";

    public string Root { get; } = Directory.CreateTempSubdirectory("bluetti-uninstall-test-").FullName;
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
            LogonTask = LogonTask,
            UpdateTask = UpdateTask,
            BrokerTask = BrokerTask,
            BrokerFolder = Path.Combine(Root, "broker"),
            Tasks = Tasks,
            Processes = new SaidProcesses(Processes, Calls),
            ServiceToNormal = (port, _) => Say($"normal on {port.ToString(CultureInfo.InvariantCulture)}", Service()),
            PowerModeOff = (_, _) => Say("power-mode off", Off),
            RemoveWake = name => { Calls.Add($"wake {name}"); return null; },
            RemoveShortcuts = () => { Calls.Add($"shortcuts, bin {(Directory.Exists(Paths.Bin) ? "there" : "gone")}"); return []; },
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
        foreach (string file in new[] { Paths.Exe, Paths.ServiceExe, Path.Combine(Paths.Previous, "x.exe"), Path.Combine(Paths.Staging, "sub", "y.exe"), Path.Combine(Paths.PowerMode, "power-mode.ps1"), Paths.DisabledTaskMarker, Paths.LockFile })
            Put(file, "program");
        foreach (string name in new[] { "modes.json", "station.db", "cloud-token.json", "service.log" }) Put(Path.Combine(Paths.Data, name), $"the user's {name}");
        Put(Paths.Config, config);
        Put(Path.Combine(FlagFolder, "power-mode.json"), "{}");
        Tasks.Put(LogonTask, TaskOf(Paths.ServiceExe, "--port 18999", ScheduledTaskState.Running));
        Processes.Running.Add(new FolderProcess(7, Paths.ServiceExe));
        return this;
    }

    /// <summary>A registered task that runs the program.</summary>
    public static ScheduledTaskInfo TaskOf(string command, string arguments, ScheduledTaskState state = ScheduledTaskState.Ready) =>
        new($"""<Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Actions><Exec><Command>{SecurityElement.Escape(command)}</Command><Arguments>{SecurityElement.Escape(arguments)}</Arguments></Exec></Actions></Task>""", "D:", state, true);

    /// <summary>The path with {0} as the test's own folder.</summary>
    public string Here(string? path) => path?.Replace("{0}", Root, StringComparison.Ordinal) ?? "";

    public static void Put(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    public Task<int> RunAsync(bool deleteData = false) =>
        new Uninstaller(World, Output, Error).RunAsync(new UninstallOptions(deleteData), TestContext.Current.CancellationToken);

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
