using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using BluettiWatcher.Install.Windows;
using BluettiWatcher.Modes;

namespace BluettiWatcher.Install;

/// <summary>
/// Removes an installation, in this order: the update task, what a power mode changed, the service and its task, the other
/// tasks, the shortcuts, the files. A step that fails is named and never keeps the next one; what is gone already is no
/// failure, so a second run finishes what a first one left.
/// </summary>
internal sealed class Uninstaller(UninstallWorld world, TextWriter output, TextWriter error)
{
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(500);
    /// <summary>30 s for the processes to end, as the swap of an install waits.</summary>
    private const int ExitLooks = 60;
    /// <summary>10 s for an ended program, or an antivirus reading its file, to let go.</summary>
    private const int DeleteTries = 20;
    private const int SharingViolation = unchecked((int)0x80070020);

    private readonly InstallPaths _paths = world.Paths;
    private readonly List<string> _problems = [];

    public async Task<int> RunAsync(UninstallOptions options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (Refusal() is { } refused) return await CouldNotRunAsync(refused);
        bool lockWasThere = File.Exists(_paths.LockFile);
        using var held = TakeLock(out string? locked);
        if (locked is not null) return await CouldNotRunAsync(locked);
        // A data folder that is a link and is to go whole: only the link goes, nothing behind it.
        bool linkGoes = options.DeleteData && UninstallFiles.IsLink(_paths.Data);
        var config = ReadConfig();
        await RemoveUpdateTaskAsync(ct);
        await StopServiceAsync(config, options, ct);
        RemoveOtherTasks(config);
        if (!linkGoes) await DeleteProgramAsync(ct);
        if (options.DeleteData) await DeleteDataAsync(config, linkGoes, ct);
        if (held is not null)
        {
            // Released only now that every other file is gone. An install that takes it meanwhile keeps its folder.
            await held.DisposeAsync();
            if (!(linkGoes && lockWasThere)) Try(() => File.Delete(_paths.LockFile));
        }
        if (options.DeleteData) Try(() => DeleteDataFolder(linkGoes));
        NameElevated(config);
        return await EndAsync(options);
    }

    // ---- before anything is changed

    /// <summary>Why nothing may be deleted; null = the paths are the program's own and this run lies outside them.</summary>
    private string? Refusal()
    {
        if (!Path.IsPathFullyQualified(world.Home) || !Path.IsPathFullyQualified(_paths.Data) || !Same(_paths.Data, Path.Combine(world.Home, UninstallWorld.DataFolderName)))
            return $"'{_paths.Data}' is not the program's own folder; nothing was deleted";
        if (!Path.IsPathFullyQualified(world.FlagFolder) || !string.Equals(Path.GetFileName(Path.GetFullPath(world.FlagFolder)), UninstallWorld.FlagFolderName, StringComparison.OrdinalIgnoreCase))
            return $"'{world.FlagFolder}' is not the program's own folder; nothing was deleted";
        return WindowsFolderProcesses.IsUnder(Path.GetFullPath(world.Process), _paths.Data)
            ? "this exe lies in the folder it would delete; copy it to another folder and run it there"
            : null;
    }

    private static bool Same(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The lock of install, update and uninstall; <paramref name="problem"/> says why it could not be taken. Null without a
    /// problem = there is no data folder an install could be working on.
    /// </summary>
    private FileStream? TakeLock(out string? problem)
    {
        problem = null;
        try { return new FileStream(_paths.LockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = e.HResult == SharingViolation
                ? "an install or an update is at work; try again in a few minutes"
                : $"{_paths.LockFile} could not be opened: {e.Message}";
            return null;
        }
    }

    /// <summary>The names the installed service takes from its config.json; the defaults when there is none or it cannot be read.</summary>
    private StationConfig ReadConfig()
    {
        StationConfig config;
        try { config = StationConfig.Load(["--config", _paths.Config]); }
        catch (Exception e) when (e is ArgumentException or FormatException or OverflowException or JsonException or IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"{_paths.Config} could not be read, the default names are used: {e.Message}");
            config = new StationConfig();
        }
        if (Same(config.DataDir, new StationConfig().DataDir)) config.DataDir = _paths.Data;
        return config;
    }

    // ---- tasks and processes

    private async Task RemoveUpdateTaskAsync(CancellationToken ct)
    {
        if (Ours(world.UpdateTask, t => t.RunsFileOf(_paths.Data)) is null) return;
        TryQuietly(() => world.Tasks.Stop(world.UpdateTask));
        Try(() => world.Tasks.Delete(world.UpdateTask));
        // The scheduler ends only the window host: what runs behind it is ended here, before the service is asked anything.
        await EndProcessesAsync(Path.Combine(_paths.Data, "update"), ct);
    }

    /// <summary>The task when it is there and ours; one that is not ours is named and left alone.</summary>
    private UninstallTask? Ours(string name, Func<UninstallTask, bool> isOurs)
    {
        UninstallTask? ours = null;
        Try(() =>
        {
            if (world.Tasks.Read(name) is not { } info) return;
            var task = UninstallTask.Parse(info.Xml);
            if (isOurs(task)) ours = task;
            else output.WriteLine($"The task '{name}' is not one of Bluetti Watcher; it was left as it is.");
        });
        return ours;
    }

    private async Task StopServiceAsync(StationConfig config, UninstallOptions options, CancellationToken ct)
    {
        bool installed = Directory.Exists(_paths.Bin);
        var task = Ours(world.LogonTask, t => t.RunsFrom(_paths.Bin));
        bool runs = IsRunning(task is not null);
        string choiceFile = Path.Combine(config.DataDir, ModesStore.FileName);
        byte[]? choice = null;
        if (runs && !options.DeleteData && File.Exists(choiceFile)) Try(() => choice = File.ReadAllBytes(choiceFile));

        string? owed = await ToNormalAsync(config, runs ? task?.Port ?? config.Port : null, ct);
        if (task is not null)
        {
            // Disabled first: its 5-minute trigger would start the service again. The delete below says what Windows refuses.
            TryQuietly(() => world.Tasks.SetEnabled(world.LogonTask, false));
            TryQuietly(() => world.Tasks.Stop(world.LogonTask));
        }
        bool ended = await EndProcessesAsync(_paths.Bin, ct);
        // What the service wrote until it ended (an emergency in the flag, a mode it kept) has no owner from here on.
        if (runs) owed = await AskAsync(() => world.PowerModeOff(config, ct));
        if (owed is not null) Problem($"what the power mode changed was not put back: {owed}");
        else if (installed) NameChanges(config);
        if (task is not null) Try(() => world.Tasks.Delete(world.LogonTask));
        if (ended && choice is not null) Try(() => PutBack(choiceFile, choice));
    }

    private bool IsRunning(bool hasTask)
    {
        bool runs = false;
        Try(() => runs = world.Processes.List(_paths.Bin).Count > 0 || (hasTask && world.Tasks.Read(world.LogonTask)?.State == ScheduledTaskState.Running));
        return runs;
    }

    /// <summary>Through the service that runs on <paramref name="port"/> (null = none runs), else by the command; null = put back, else why not.</summary>
    private async Task<string?> ToNormalAsync(StationConfig config, int? port, CancellationToken ct)
    {
        if (port is { } at)
        {
            if (await AskAsync(() => world.ServiceToNormal(at, ct)) is not { } why) return null;
            await output.WriteLineAsync($"The service did not switch to the mode Normal ({why}); power-mode off is used instead.".AsMemory(), ct);
        }
        return await AskAsync(() => world.PowerModeOff(config, ct));
    }

    private void NameChanges(StationConfig config) => Try(() =>
    {
        if (UninstallModes.StillChanged(config.DataDir) is { Count: > 0 } changed)
            Problem($"some changes of the power mode may still be on ({string.Join(", ", changed)}); check them in the Windows settings");
    });

    /// <summary>The user's own choice of a mode: the Normal of this run would hold a later installation in it until Auto is pressed.</summary>
    private static void PutBack(string file, byte[] bytes)
    {
        if (File.Exists(file) && File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes)) return;
        string tmp = file + ".uninstall.tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, file, overwrite: true);
    }

    private async Task<bool> EndProcessesAsync(string folder, CancellationToken ct)
    {
        IReadOnlyList<FolderProcess> left = [];
        for (int looks = ExitLooks; ; looks--)
        {
            bool listed = Try(() =>
            {
                if (world.Processes.List(folder).Count > 0) world.Processes.Kill(folder);
                left = world.Processes.List(folder);
            });
            if (!listed) return false;
            if (left.Count == 0) return true;
            if (looks == 0) break;
            await world.Delay(Pause, ct);
        }
        Problem($"still running: {string.Join(", ", left.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.ExePath} (pid {p.Id})")))}");
        return false;
    }

    private void RemoveOtherTasks(StationConfig config)
    {
        string endTask = config.PowerModeTaskPrefix + "End";
        if (Ours(endTask, t => t.RunsFileOf(_paths.Data)) is not null) Try(() => world.Tasks.Delete(endTask));
        Try(() => { if (world.RemoveWake(config.WakeTaskName) is { } why) Problem(why); });
        Try(() => { foreach (string line in world.RemoveShortcuts()) Problem(line); });
    }

    // ---- files

    private Task DeleteProgramAsync(CancellationToken ct) =>
        DeleteAsync([_paths.Bin, _paths.Staging, _paths.Previous, _paths.Bin + ".failed", _paths.PowerMode, _paths.DisabledTaskMarker], ct);

    private async Task DeleteDataAsync(StationConfig config, bool linkGoes, CancellationToken ct)
    {
        // config.json may name any folder of the PC: what lies outside the program's own one is never deleted.
        if (!Same(config.DataDir, _paths.Data)) Problem($"{config.DataDir} was kept: config.json puts the data there, outside the program's own folder; delete it yourself");
        if (!WindowsFolderProcesses.IsUnder(Path.GetFullPath(config.CloudTokenFile), _paths.Data) && File.Exists(config.CloudTokenFile))
            Problem($"{config.CloudTokenFile} was kept: config.json puts the cloud sign-in there, outside the program's own folder; delete it yourself");

        await DeleteAsync([world.FlagFolder], ct);
        if (linkGoes || !Directory.Exists(_paths.Data)) return;
        IReadOnlyList<string> entries = [];
        Try(() => entries = [.. Directory.GetFileSystemEntries(_paths.Data).Where(e => !Same(e, _paths.LockFile))]);
        await DeleteAsync(entries, ct);
    }

    private async Task DeleteAsync(IReadOnlyList<string> targets, CancellationToken ct)
    {
        for (int tries = DeleteTries; ; tries--)
        {
            List<string> left = [.. targets.SelectMany(UninstallFiles.Delete)];
            if (left.Count > 0 && tries > 0)
            {
                await world.Delay(Pause, ct);
                continue;
            }
            _problems.AddRange(left.Where(line => !_problems.Contains(line)));   // bin is tried again with the whole data folder
            return;
        }
    }

    /// <summary>Never with what is in it: a file that stayed is named already, and an install may have begun by now.</summary>
    private void DeleteDataFolder(bool linkGoes)
    {
        if (!Directory.Exists(_paths.Data)) return;
        if (linkGoes) output.WriteLine($"{_paths.Data} was a link; only the link was removed, its files stay in {new DirectoryInfo(_paths.Data).LinkTarget}.");
        if (linkGoes || !Directory.EnumerateFileSystemEntries(_paths.Data).Any()) Directory.Delete(_paths.Data);
    }

    // ---- what is said

    /// <summary>What only an administrator can remove, with the README's commands for it.</summary>
    private void NameElevated(StationConfig config)
    {
        if (IsThere(world.BrokerTask) || Directory.Exists(world.BrokerFolder))
            output.WriteLine($"The admin broker ({world.BrokerTask}) stays, as only an administrator can remove it. In an elevated PowerShell: "
                + $"Unregister-ScheduledTask -TaskName {world.BrokerTask} -Confirm:$false -ErrorAction SilentlyContinue; "
                + "Remove-Item -Recurse \"$env:ProgramFiles\\BluettiWatcher\", \"$env:ProgramData\\BluettiWatcherBroker\" -ErrorAction SilentlyContinue");
        string prefix = config.PowerModeTaskPrefix;
        if (IsThere(prefix + "GpuCap") || IsThere(prefix + "GpuRestore"))
            output.WriteLine($"The GPU tasks stay, as only an administrator can remove them. In an elevated PowerShell: Get-ScheduledTask -TaskName '{prefix}*' | Unregister-ScheduledTask -Confirm:$false");
    }

    private bool IsThere(string task)
    {
        try { return world.Tasks.Read(task) is not null; }
        catch (Win32Exception) { return true; }   // there, and not this user's to read
        catch (ArgumentException) { return false; }   // no task can have that name
    }

    private async Task<int> CouldNotRunAsync(string why)
    {
        await error.WriteLineAsync($"{Cli.ErrorPrefix}COULD NOT RUN: {why}");
        return InstallExit.CouldNotRun;
    }

    private async Task<int> EndAsync(UninstallOptions options)
    {
        if (_problems.Count == 0)
        {
            string kept = !options.DeleteData && Directory.Exists(_paths.Data) ? $" Your settings and history stay in {_paths.Data}." : "";
            await output.WriteLineAsync($"Bluetti Watcher is removed.{kept}");
            return InstallExit.Done;
        }
        foreach (string problem in _problems) await output.WriteLineAsync(problem);
        // One line, the last: the wizard shows it.
        string more = _problems.Count > 1 ? string.Create(CultureInfo.InvariantCulture, $" (and {_problems.Count - 1} more)") : "";
        await error.WriteLineAsync($"{Cli.ErrorPrefix}not everything was removed: {_problems[0]}{more}");
        return InstallExit.Failed;
    }

    private void Problem(string text) => _problems.Add(text);

    private static bool IsFailure(Exception e) => e is not (OutOfMemoryException or OperationCanceledException);

    /// <summary>A step: its failure is named at the end, and the next step runs; false = it failed.</summary>
    private bool Try(Action step)
    {
        try { step(); return true; }
        catch (Exception e) when (IsFailure(e)) { Problem(e.Message); return false; }
    }

    /// <summary>A step whose failure a later one shows too: said, not counted.</summary>
    private void TryQuietly(Action step)
    {
        try { step(); }
        catch (Exception e) when (IsFailure(e)) { output.WriteLine(e.Message); }
    }

    private static async Task<string?> AskAsync(Func<Task<string?>> ask)
    {
        try { return await ask(); }
        catch (Exception e) when (IsFailure(e)) { return e.Message; }
    }
}
