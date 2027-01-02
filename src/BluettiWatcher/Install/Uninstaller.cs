using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using BluettiWatcher.Install.Windows;
using BluettiWatcher.Modes;
using BluettiWatcher.Update;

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

    private readonly InstallPaths _paths = world.Paths;
    private readonly List<InstallProblem> _problems = [];
    /// <summary>The tasks that are not ours and are named already.</summary>
    private readonly HashSet<string> _foreign = new(StringComparer.Ordinal);

    public async Task<int> RunAsync(UninstallOptions options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (Refusal(options) is { } refused) return await CouldNotRunAsync(InstallProblem.Failed(refused));
        if (world.SessionUser() is { } user && !string.Equals(user, world.UserSid, StringComparison.Ordinal)) return await CouldNotRunAsync(InstallProblem.OtherUser);
        if (!options.WakeOnly && IsLocked()) return await CouldNotRunAsync(InstallProblem.NeedsAdmin);
        bool lockWasThere = File.Exists(_paths.LockFile);
        using var held = TakeLock(out var locked);
        if (locked is not null) return await CouldNotRunAsync(locked);
        var config = ReadConfig();
        if (options.WakeOnly) return await RemoveWakeOnlyAsync(config.WakeTaskName);
        // A data folder that is a link and is to go whole: only the link goes, nothing behind it.
        bool linkGoes = options.DeleteData && UninstallFiles.IsLink(_paths.Data);
        await RemoveUpdateTaskAsync(ct);
        await StopServiceAsync(config, options, ct);
        // Once more, as the service lived on until now: it may have handed an update over, and that would install the program again.
        await EndProcessesAsync(UpdateFolder, ct);
        await RemoveUpdateTaskAsync(ct);
        RemoveOtherTasks(config);
        await DeleteAsync(world.RemoveShortcuts, ct);
        if (!linkGoes) await DeleteProgramAsync(ct);
        if (options.DeleteData) await DeleteDataAsync(config, linkGoes, ct);
        if (held is not null)
        {
            // Released only now that every other file is gone. An install that takes it meanwhile keeps its folder.
            await held.DisposeAsync();
            if (!(linkGoes && lockWasThere)) Try(() => File.Delete(_paths.LockFile));
        }
        if (options.DeleteData)
        {
            if (linkGoes) await output.WriteLineAsync($"{_paths.Data} was a link; only the link was removed, its files stay in {new DirectoryInfo(_paths.Data).LinkTarget}.".AsMemory(), ct);
            await DeleteAsync(() => DeleteDataFolder(linkGoes), ct);
        }
        NameElevated(config);
        string kept = !options.DeleteData && Directory.Exists(_paths.Data) ? $" Your settings and history stay in {_paths.Data}." : "";
        return await EndAsync($"Bluetti Watcher is removed.{kept}");
    }

    // ---- before anything is changed

    /// <summary>Why nothing may be deleted; null = the paths are the program's own and this run lies outside them, when it deletes any.</summary>
    private string? Refusal(UninstallOptions options)
    {
        if (!Path.IsPathFullyQualified(world.Home) || !Path.IsPathFullyQualified(_paths.Data) || !UpdateInstaller.Same(_paths.Data, Path.Combine(world.Home, UninstallWorld.DataFolderName)))
            return $"'{_paths.Data}' is not the program's own folder. Nothing was deleted.";
        if (!Path.IsPathFullyQualified(world.FlagFolder) || !string.Equals(Path.GetFileName(Path.GetFullPath(world.FlagFolder)), UninstallWorld.FlagFolderName, StringComparison.OrdinalIgnoreCase))
            return $"'{world.FlagFolder}' is not the program's own folder. Nothing was deleted.";
        return !options.WakeOnly && (WindowsFolderProcesses.IsUnder(Path.GetFullPath(world.Process), _paths.Data) || WindowsFolderProcesses.IsUnder(RealPath.Of(world.Process), RealPath.Of(_paths.Data)))
            ? "This exe lies in the folder it would delete. Copy it to another folder and run it there."
            : null;
    }

    /// <summary>The logon task is ours and this process may not change it: the service could be neither stopped nor kept from starting again.</summary>
    private bool IsLocked()
    {
        try { return world.Tasks.Read(world.LogonTask) is { } task && UninstallTask.Parse(task.Xml).RunsFrom(_paths.Bin) && !world.MayChange(task.Sddl); }
        catch (Win32Exception e) when (TaskAccess.IsAccessDenied(e)) { return true; }
        catch (Win32Exception) { return false; }   // the step that needs the task says so
    }

    /// <summary>
    /// The lock of install, update and uninstall; <paramref name="problem"/> says why it could not be taken. Null without a
    /// problem = there is no data folder an install could be working on.
    /// </summary>
    private FileStream? TakeLock(out InstallProblem? problem)
    {
        problem = null;
        try
        {
            var held = InstallLock.Take(_paths.LockFile);
            if (held is null) problem = InstallProblem.Busy;
            return held;
        }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = InstallProblem.Failed($"{_paths.LockFile} could not be opened: {FailureText.Of(e)}");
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
            output.WriteLine($"{_paths.Config} could not be read, the default names are used: {FailureText.Of(e)}");
            config = new StationConfig();
        }
        if (UpdateInstaller.Same(config.DataDir, new StationConfig().DataDir)) config.DataDir = _paths.Data;
        return config;
    }

    // ---- tasks and processes

    private async Task RemoveUpdateTaskAsync(CancellationToken ct)
    {
        if (Ours(world.UpdateTask, (t, _) => t.RunsFileOf(_paths.Data)) is null) return;
        TryQuietly(() => world.Tasks.Stop(world.UpdateTask));
        Try(() => world.Tasks.Delete(world.UpdateTask), InstallProblem.TaskRefused);
        // The scheduler ends only the window host: what runs behind it is ended here, before the service is asked anything.
        await EndProcessesAsync(UpdateFolder, ct);
    }

    /// <summary>The task when it is there and ours, by what it runs or by its XML; one that is not ours is named and left alone.</summary>
    private UninstallTask? Ours(string name, Func<UninstallTask, string, bool> isOurs)
    {
        UninstallTask? ours = null;
        Try(() =>
        {
            if (world.Tasks.Read(name) is not { } info) return;
            var task = UninstallTask.Parse(info.Xml);
            if (isOurs(task, info.Xml)) ours = task;
            else if (_foreign.Add(name)) output.WriteLine($"The task '{name}' is not one of Bluetti Watcher; it was left as it is.");
        }, InstallProblem.TaskRefused);
        return ours;
    }

    private async Task StopServiceAsync(StationConfig config, UninstallOptions options, CancellationToken ct)
    {
        bool installed = Directory.Exists(_paths.Bin);
        var task = Ours(world.LogonTask, (t, _) => t.RunsFrom(_paths.Bin));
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
        if (owed is not null) Problem(InstallProblem.Failed($"What the power mode changed was not put back: {owed}"));
        else if (installed) NameChanges(config);
        if (task is not null) Try(() => world.Tasks.Delete(world.LogonTask), InstallProblem.TaskRefused);
        if (ended && choice is not null) Try(() => PutBack(choiceFile, choice));
    }

    private bool IsRunning(bool hasTask)
    {
        bool runs = false;
        Try(() => runs = world.Processes.List(RealPath.Of(_paths.Bin)).Count > 0 || (hasTask && world.Tasks.Read(world.LogonTask)?.State == ScheduledTaskState.Running));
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
            Problem(InstallProblem.Failed($"Some changes of the power mode may still be on ({string.Join(", ", changed)}). Check them in the Windows settings."));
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
        folder = RealPath.Of(folder);   // the data folder can be a link: Windows names a process by the folder behind it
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
        foreach (var p in left) Problem(InstallProblem.FileHeld(string.Create(CultureInfo.InvariantCulture, $"{p.ExePath} (pid {p.Id})")), $"{p.ExePath} could not be ended");
        return false;
    }

    private void RemoveOtherTasks(StationConfig config)
    {
        string endTask = config.PowerModeTaskPrefix + "End";
        if (Ours(endTask, (t, _) => t.RunsFileOf(_paths.Data)) is not null) Try(() => world.Tasks.Delete(endTask), InstallProblem.TaskRefused);
        // Read here first: what the removal answers does not tell a task that is not ours from one Windows keeps.
        if (Ours(config.WakeTaskName, (_, xml) => world.IsWakeTask(xml)) is not null)
            Try(() => { if (world.RemoveWake(config.WakeTaskName) is { } why) Problem(InstallProblem.TaskRefused, why); }, InstallProblem.TaskRefused);
    }

    private async Task<int> RemoveWakeOnlyAsync(string name)
    {
        if (world.RemoveWake(name) is { } why) Problem(InstallProblem.Failed(why));
        return await EndAsync($"The wake task '{name}' is removed.");
    }

    // ---- files

    private Task DeleteProgramAsync(CancellationToken ct) =>
        DeleteAsync([_paths.Bin, _paths.Staging, _paths.Previous, _paths.Bin + ".failed", _paths.PowerMode, _paths.DisabledTaskMarker, UpdateFolder, Path.Combine(_paths.Data, "update.log")], ct);

    /// <summary>The downloaded and unpacked releases.</summary>
    private string UpdateFolder => Path.Combine(_paths.Data, "update");

    private async Task DeleteDataAsync(StationConfig config, bool linkGoes, CancellationToken ct)
    {
        // config.json may name any folder of the PC: what lies outside the program's own one is never deleted.
        if (!UpdateInstaller.Same(config.DataDir, _paths.Data)) Problem(InstallProblem.Failed($"{config.DataDir} was kept: config.json puts the data there, outside the program's own folder. Delete it yourself."));
        if (!WindowsFolderProcesses.IsUnder(Path.GetFullPath(config.CloudTokenFile), _paths.Data) && File.Exists(config.CloudTokenFile))
            Problem(InstallProblem.Failed($"{config.CloudTokenFile} was kept: config.json puts the cloud sign-in there, outside the program's own folder. Delete it yourself."));

        await DeleteAsync([world.FlagFolder], ct);
        if (linkGoes || !Directory.Exists(_paths.Data)) return;
        IReadOnlyList<string> entries = [];
        Try(() => entries = [.. Directory.GetFileSystemEntries(_paths.Data).Where(e => !UpdateInstaller.Same(e, _paths.LockFile))]);
        await DeleteAsync(entries, ct);
    }

    private Task DeleteAsync(IReadOnlyList<string> targets, CancellationToken ct) => DeleteAsync(() => targets.SelectMany(UninstallFiles.Delete), ct);

    /// <summary>Again until nothing stays or the time is up; <paramref name="delete"/> returns each file that stayed, with the reason.</summary>
    private async Task DeleteAsync(Func<IEnumerable<(string Path, string Why)>> delete, CancellationToken ct)
    {
        for (int tries = DeleteTries; ; tries--)
        {
            List<(string Path, string Why)> left = [];
            if (!Try(() => left = [.. delete()])) return;
            if (left.Count > 0 && tries > 0)
            {
                await world.Delay(Pause, ct);
                continue;
            }
            foreach (var (path, why) in left) Problem(InstallProblem.FileHeld(path), $"{path} could not be deleted ({why})");
            return;
        }
    }

    /// <summary>
    /// Never with what is in it: a file that stayed is named already, and an install may have begun by now. Returns the folder
    /// when it is held: a program the service had started outlives it by a moment with this as its working folder.
    /// </summary>
    private IEnumerable<(string Path, string Why)> DeleteDataFolder(bool linkGoes)
    {
        try
        {
            if (Directory.Exists(_paths.Data) && (linkGoes || !Directory.EnumerateFileSystemEntries(_paths.Data).Any())) Directory.Delete(_paths.Data);
            return [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return [(_paths.Data, FailureText.Of(e))]; }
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

    private async Task<int> CouldNotRunAsync(InstallProblem why)
    {
        await error.WriteLineAsync(why.ToString());
        return InstallExit.CouldNotRun;
    }

    private async Task<int> EndAsync(string done)
    {
        if (_problems.Count == 0)
        {
            await output.WriteLineAsync(done);
            return InstallExit.Done;
        }
        foreach (var problem in _problems) await output.WriteLineAsync(problem.Sentence);
        // One line, the last: the wizard reads its code. The first problem is most often the cause of the others.
        await error.WriteLineAsync(_problems[0].ToString());
        return InstallExit.Failed;
    }

    /// <summary>Kept once: bin is tried again with the whole data folder. <paramref name="detail"/> says what the sentence of a code does not.</summary>
    private void Problem(InstallProblem problem, string? detail = null)
    {
        if (_problems.Contains(problem)) return;
        _problems.Add(problem);
        if (detail is not null) output.WriteLine(detail);
    }

    private static bool IsFailure(Exception e) => e is not (OutOfMemoryException or OperationCanceledException);

    /// <summary>A step: its failure is named at the end, and the next step runs; false = it failed.</summary>
    private bool Try(Action step, InstallProblem? known = null)
    {
        try { step(); return true; }
        catch (Exception e) when (IsFailure(e)) { Problem(known ?? InstallProblem.Failed(FailureText.Of(e)), known is null ? null : FailureText.Of(e)); return false; }
    }

    /// <summary>A step whose failure a later one shows too: said, not counted.</summary>
    private void TryQuietly(Action step)
    {
        try { step(); }
        catch (Exception e) when (IsFailure(e)) { output.WriteLine(FailureText.Of(e)); }
    }

    private static async Task<string?> AskAsync(Func<Task<string?>> ask)
    {
        try { return await ask(); }
        catch (Exception e) when (IsFailure(e)) { return FailureText.Of(e); }
    }
}
