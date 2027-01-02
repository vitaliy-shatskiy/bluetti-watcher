using System.Diagnostics;
using System.Globalization;
using BluettiWatcher.Install;
using BluettiWatcher.Install.Windows;
using BluettiWatcher.Tests.Install;
using BluettiWatcher.Update;

namespace BluettiWatcher.Tests.Update;

/// <summary>
/// An installation in a temp folder with version 1 in bin and the release 2.2.1 unpacked, whose exe is the text "2". All of
/// its state lies in files, the tasks' too, so that the run after a power loss starts from what the cut one left. Every change
/// is a step: of the run itself, of the tasks and of the installer, which follows the order of the swap's rules.
/// </summary>
internal sealed class UpdateRunWorld
{
    public const string Old = "1", New = "2";
    private const string MainOff = "main.off", UpdateThere = "update.there";

    private readonly string _state;
    private readonly int _cutAt;

    /// <param name="data">The data directory; <see cref="Create"/> has filled it.</param>
    /// <param name="cutAt">The number of the step before which the process ends itself, as a power loss ends it; 0 = none.</param>
    public UpdateRunWorld(string data, int cutAt = 0)
    {
        (Paths, _state, _cutAt) = (new UpdateRunPaths(new InstallPaths(data), Ux.V221), Path.Combine(data, "state"), cutAt);
        Install = Swap;
        var main = new ScheduledTaskInfo("", "", ScheduledTaskState.Ready, Enabled: !Has(MainOff));
        Tasks.Put(UpdateInstaller.MainTask, main);
        if (Has(UpdateThere)) Tasks.Put(UpdateInstaller.TemporaryTask, main with { State = ScheduledTaskState.Running, Enabled = true });
        Tasks.Before = call =>
        {
            Step(call);
            switch (call)
            {
                case "disable BluettiWatcher": Put(MainOff); break;
                case "enable BluettiWatcher": File.Delete(Path.Combine(_state, MainOff)); break;
                case "register BluettiWatcherUpdate": Put(UpdateThere); break;
                case "delete BluettiWatcherUpdate": File.Delete(Path.Combine(_state, UpdateThere)); break;
            }
        };
    }

    public UpdateRunPaths Paths { get; }
    public FakeScheduledTasks Tasks { get; } = new();
    public SteppingClock Clock { get; } = new(Ux.Noon);
    public TimeSpan Uptime { get; set; } = TimeSpan.FromDays(1);
    public Func<IReadOnlyList<string>, Action<string>, Task<int?>> Install { get; set; }
    public List<string> Arguments { get; } = [];
    public List<string> Steps { get; } = [];
    public StringWriter Said { get; } = new(CultureInfo.InvariantCulture);
    /// <summary>A step at which something fails.</summary>
    public Action<string>? OnStep { get; set; }

    public string Exe => Read(Paths.Install.Exe) ?? "none";
    public string? Result => Read(Paths.Result);
    public string Log => Read(Paths.Log) ?? "";
    public bool TaskThere => Has(UpdateThere);
    public bool Unverified { set { if (value) Write(Path.Combine(Paths.Install.Bin, InstallPaths.UnverifiedName), ""); } }
    /// <summary>A version that passed runs, the logon task is enabled, the temporary task and every file of the run are gone.</summary>
    public bool IsOver => !File.Exists(Path.Combine(Paths.Install.Bin, InstallPaths.UnverifiedName)) && File.Exists(Paths.Install.Exe) && !Has(MainOff) && !TaskThere
        && !File.Exists(Paths.Request) && !File.Exists(Paths.Running);

    private UpdateSupervisor Supervisor => new(Paths, new UpdateRunPorts(Tasks, (arguments, say) =>
    {
        Arguments.Add(string.Join(' ', arguments));
        return Install(arguments, say);
    }, () => Uptime, Clock, "S-1-5-21-1-2-3-1001", () => TestTask.Sddl) { BeforeStep = Step }, Said);

    public Task<int> RunAsync() => Supervisor.RunAsync();

    public int Register() => Supervisor.Register();

    /// <summary>Version 1 installed and running, the request for 2.2.1 written, its task registered.</summary>
    public static UpdateRunWorld Create(string data)
    {
        var paths = new UpdateRunPaths(new InstallPaths(data), Ux.V221);
        foreach (string folder in new[] { paths.Install.Bin, Path.GetDirectoryName(paths.Exe)!, Path.Combine(data, "state") }) Directory.CreateDirectory(folder);
        Write(paths.Install.Exe, Old);
        Write(paths.Exe, New);
        Write(Path.Combine(data, "state", UpdateThere), "");
        var world = new UpdateRunWorld(data);
        world.Request();
        return world;
    }

    /// <summary>request.json exactly as 2.2.0 writes it.</summary>
    public void Request(string version = "2.2.1", string port = "18977", double minutesAgo = 0.1) =>
        Write(Paths.Request, $$"""{"version":"{{version}}","from":"2.2.0","port":{{port}},"auto":false,"requestedAt":"{{Ux.Noon.AddMinutes(-minutesAgo).UtcDateTime:O}}"}""");

    /// <summary>The installer: version 2 in, passed; with --repair the last version that passed.</summary>
    private Task<int?> Swap(IReadOnlyList<string> arguments, Action<string> say)
    {
        var at = Paths.Install;
        string mark = Path.Combine(at.Bin, InstallPaths.UnverifiedName);
        if (arguments.Contains("--unattended"))
        {
            Step("stage");
            Directory.CreateDirectory(at.Staging);
            Write(Path.Combine(at.Staging, InstallPaths.ExeName), New);
            Write(Path.Combine(at.Staging, InstallPaths.UnverifiedName), "");
            Tasks.SetEnabled(UpdateInstaller.MainTask, false);
            Move(at.Bin, at.Previous);
            Move(at.Staging, at.Bin);
            Tasks.SetEnabled(UpdateInstaller.MainTask, true);
            Step("health");
            File.Delete(mark);
        }
        else if (Directory.Exists(at.Previous) && (!Directory.Exists(at.Bin) || File.Exists(mark)))
        {
            if (Directory.Exists(at.Bin)) Move(at.Bin, at.Bin + ".failed");
            Move(at.Previous, at.Bin);
        }
        if (Has(MainOff)) Tasks.SetEnabled(UpdateInstaller.MainTask, true);
        foreach (string left in new[] { at.Previous, at.Staging, at.Bin + ".failed" }.Where(Directory.Exists))
        {
            Step("clean");
            Directory.Delete(left, recursive: true);
        }
        say("installed");
        return Task.FromResult<int?>(InstallExit.Done);
    }

    private void Move(string from, string to)
    {
        Step($"move {Path.GetFileName(from)}");
        Directory.Move(from, to);
    }

    private void Step(string name)
    {
        Steps.Add(name);
        if (Steps.Count == _cutAt)
        {
            using var me = Process.GetCurrentProcess();
            me.Kill();
            Thread.Sleep(Timeout.Infinite);   // nothing after the cut runs while Windows ends the process
        }
        OnStep?.Invoke(name);
    }

    private bool Has(string flag) => File.Exists(Path.Combine(_state, flag));
    private void Put(string flag) => Write(Path.Combine(_state, flag), "");
    public static void Write(string path, string text) => File.WriteAllText(path, text);
    private static string? Read(string path) => File.Exists(path) ? File.ReadAllText(path) : null;
}
