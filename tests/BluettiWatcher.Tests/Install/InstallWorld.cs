using System.Globalization;
using BluettiWatcher.Install;
using BluettiWatcher.Install.Windows;
using BluettiWatcher.Tests.Modes;

namespace BluettiWatcher.Tests.Install;

/// <summary>
/// A release and an installation in a temp folder, the scheduler, the processes and the ports in memory, a clock that never
/// waits. An exe is a text file "v1", which is version 1.0.0. Every step a run takes is in <see cref="Trace"/>.
/// </summary>
internal sealed class InstallWorld : IDisposable
{
    public const string Task = "BluettiWatcher";   // of the scheduler in memory
    public const string UserSid = "S-1-5-21-1-2-3-1001";
    public static string AccessList { get; } = TaskAccess.FullControl(UserSid);
    /// <summary>What a task registered from an elevated shell lets the user do: read and start it.</summary>
    public const string ElevatedList = $"D:(A;;FA;;;BA)(A;;FA;;;SY)(A;;FRFX;;;{UserSid})";
    public const int Port = 18940;

    private readonly string _root = RealPath.Of(Directory.CreateTempSubdirectory("bluetti-install-test-").FullName);
    private int _images;

    public InstallWorld()
    {
        Paths = new InstallPaths(Path.Combine(_root, "data"));
        ReleaseBin = Path.Combine(_root, "release", "bin");
        Seams = new InstallSeams(
            Tasks, new HookedProcesses(Processes, Step), Ports, new HookedFiles(Step), Clock,
            _ => AccessList,
            (_, _) => Told("grant", GrantProblem),
            (name, _) => Told($"wake {name}", WakeProblem),
            (port, onlyExisting) =>
            {
                Step($"shortcuts {port}{(onlyExisting ? " existing" : "")}");
                return ShortcutProblems;
            },
            port =>
            {
                Step($"health {port}");
                return System.Threading.Tasks.Task.FromResult(Healthy());
            },
            VersionOf,
            (version, exe) => Told($"apps {version} {In(Path.GetDirectoryName(exe)!)}", AppsProblem),   // an exe of ours lies in a folder
            sddl => TaskAccess.HasFullControl(sddl, Accounts),
            () => SessionUser,
            () =>
            {
                Step("no shortcuts");
                return [];
            });
        Tasks.Before = call => Step(call.Split(' ')[0]);
        Directory.CreateDirectory(Paths.Data);
    }

    public InstallPaths Paths { get; }
    public string ReleaseBin { get; }
    public InstallSeams Seams { get; set; }
    public FakeScheduledTasks Tasks { get; } = new();
    public FakeFolderProcesses Processes { get; } = new();
    public FakePortOwner Ports { get; } = new();
    public JumpClock Clock { get; } = new();
    public StringWriter Output { get; } = new();
    public StringWriter Error { get; } = new();

    public Func<bool> Healthy { get; set; } = () => true;
    public string? GrantProblem { get; set; }
    public string? WakeProblem { get; set; }
    public string? AppsProblem { get; set; }
    /// <summary>Who is signed in to the desktop; null = nobody.</summary>
    public string? SessionUser { get; set; } = UserSid;
    /// <summary>The user of this process and its groups that count.</summary>
    public HashSet<string> Accounts { get; } = new([UserSid], StringComparer.Ordinal);
    public IReadOnlyList<string> ShortcutProblems { get; set; } = [];

    /// <summary>Called before each step; it may throw, which refuses the step.</summary>
    public Action<string>? Before { get; set; }
    public List<string> Trace { get; } = [];
    /// <summary>The steps that touch the service: the task, its processes, its answer.</summary>
    public string ServiceSteps => string.Join('|', Trace.Select(s => s.Split(' ')[0]).Where(s => s is "disable" or "enable" or "stop" or "start" or "kill" or "register" or "health"));
    public string LastError => Error.ToString().TrimEnd().Split(Environment.NewLine)[^1];

    private void Step(string step)
    {
        Before?.Invoke(step);
        Trace.Add(step);
    }

    private string? Told(string step, string? answer)
    {
        Step(step);
        return answer;
    }

    // ---- what is there

    /// <summary>A bin folder of a version; a service exe in it that says which one it belongs to.</summary>
    public static void Put(string folder, int version, bool unverified = false)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, InstallPaths.ExeName), $"v{version}");
        File.WriteAllText(Path.Combine(folder, InstallPaths.ServiceExeName), $"v{version} service");
        if (unverified) File.WriteAllText(Path.Combine(folder, InstallPaths.UnverifiedName), "x");
    }

    public static void Write(string file, string text) => File.WriteAllText(file, text);

    public static string Read(string file) => File.ReadAllText(file);

    public void PutRelease(int version)
    {
        Put(ReleaseBin, version);
        string scripts = Path.Combine(_root, "release", "power-mode");
        Directory.CreateDirectory(scripts);
        File.WriteAllText(Path.Combine(scripts, "power-mode.ps1"), $"# v{version}");
    }

    public void PutTask(bool enabled = true, int port = Port, string? accessList = null) =>
        Tasks.Put(Task, new ScheduledTaskInfo(LogonTask.Xml(Paths, port, UserSid, DateTimeOffset.UnixEpoch), accessList ?? AccessList, enabled ? ScheduledTaskState.Running : ScheduledTaskState.Disabled, enabled));

    /// <summary>Version 1 installed and running, with the files a user has; the release holds version 2.</summary>
    public static InstallWorld Upgrade()
    {
        var world = new InstallWorld();
        Put(world.Paths.Bin, 1);
        world.PutTask();
        world.PutRelease(2);
        foreach (var (name, content) in UserFiles) File.WriteAllBytes(Path.Combine(world.Paths.Data, name), content);
        return world;
    }

    public static IReadOnlyDictionary<string, byte[]> UserFiles { get; } = new Dictionary<string, byte[]>(StringComparer.Ordinal)
    {
        ["config.json"] = "\uFEFF{\r\n  // мій запис\r\n  \"mac\": \"AA:BB:CC:DD:EE:01\", \"unknown\": 1\r\n}"u8.ToArray(),
        ["station.db"] = [0, 1, 2, 255, 254],
        ["station.db-wal"] = [7, 0, 7],
        ["cloud-token.json"] = "{\"token\":\"not a real one\"}"u8.ToArray(),
        ["station.json"] = "{\"address\":\"AA:BB:CC:DD:EE:02\"}"u8.ToArray(),
        ["capacity.json"] = "{\"capacityWh\":2304}"u8.ToArray(),
        ["no-hibernate"] = [],
    };

    public bool UserFilesAreAsTheyWere => UserFiles.All(f => File.ReadAllBytes(Path.Combine(Paths.Data, f.Key)).AsSpan().SequenceEqual(f.Value));

    // ---- what it became

    /// <summary>The version in a folder and whether it waits for its health check: "v2", "v2 unverified", "" for none.</summary>
    public static string In(string folder)
    {
        string exe = Path.Combine(folder, InstallPaths.ExeName);
        return File.Exists(exe) ? File.ReadAllText(exe) + (BinarySwap.IsUnverified(folder) ? " unverified" : "") : "";
    }

    public string Folders => string.Join(',', Directory.EnumerateDirectories(Paths.Data, "bin*").Select(Path.GetFileName).Order(StringComparer.Ordinal));

    public ScheduledTaskState? TaskState => Tasks.Read(Task)?.State;

    /// <summary>All files of the data folder with their contents, and the task.</summary>
    public string Everything => string.Join('\n', Directory.EnumerateFileSystemEntries(Paths.Data, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(p => p + "=" + (File.Exists(p) ? Convert.ToHexString(File.ReadAllBytes(p)) : "folder"))) + Tasks.Read(Task);

    private static Version? VersionOf(string exe) =>
        File.Exists(exe) && int.TryParse(File.ReadAllText(exe).AsSpan(1), CultureInfo.InvariantCulture, out int major) ? new Version(major, 0, 0) : null;

    // ---- runs

    public Task<int> RunAsync(InstallOptions? options = null, string? exe = null) =>
        new Installer(new InstallTarget(Paths, exe ?? Path.Combine(ReleaseBin, InstallPaths.ExeName), Task, UserSid), Seams, options ?? new InstallOptions(), Output, Error).RunAsync();

    public InstallImage TakeImage(string before)
    {
        string copy = Path.Combine(_root, "image" + _images++.ToString(CultureInfo.InvariantCulture));
        CopyAll(Paths.Data, copy);
        return new InstallImage(before, copy, Tasks.Read(Task));
    }

    /// <summary>The PC after a run that ended at the image; the release is the same.</summary>
    public static InstallWorld From(InstallImage image)
    {
        var world = new InstallWorld();
        CopyAll(image.Data, world.Paths.Data);
        if (image.Task is { } task) world.Tasks.Put(Task, task);
        world.PutRelease(2);
        return world;
    }

    private static void CopyAll(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string folder in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, folder)));
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(file) != "install.lock") File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));   // held by the run, and by nobody once it ended
        }
    }

    public void Dispose()
    {
        Output.Dispose();
        Error.Dispose();
        Directory.Delete(_root, recursive: true);
    }
}
