using System.Security.Cryptography;
using BluettiWatcher.Install.Windows;
using BluettiWatcher.Update;

namespace BluettiWatcher.Install;

/// <summary>
/// One run of <c>--install</c>: what an interrupted run left is repaired; then the release goes into bin.new while the
/// service runs, <see cref="BinarySwap"/> puts it live, and only a version that answered gets the steps after it. Progress
/// goes to <paramref name="output"/>; the last line of <paramref name="error"/> is the <see cref="InstallProblem"/> of a run that failed.
/// </summary>
internal sealed class Installer(InstallTarget target, InstallSeams seams, InstallOptions options, TextWriter output, TextWriter error)
{
    private static readonly TimeSpan HealthLimit = TimeSpan.FromSeconds(30), HealthPoll = TimeSpan.FromSeconds(1);

    private readonly InstallPaths _paths = target.Paths;
    private int _port;

    public async Task<int> RunAsync()
    {
        if (Misplaced() is { } misplaced) return Refuse(options.DryRun ? InstallExit.Failed : InstallExit.CouldNotRun, misplaced);
        if (options.DryRun)
        {
            try { return DryRun(); }
            catch (Exception e) when (e is not OperationCanceledException) { return Refuse(InstallExit.Failed, InstallProblem.Of(e), FailureText.Of(e)); }
        }
        if (IsOtherUser()) return Refuse(InstallExit.CouldNotRun, InstallProblem.OtherUser);
        using var held = Hold(out InstallProblem refused);
        if (held is null) return Refuse(InstallExit.CouldNotRun, refused);
        try { return await ApplyAsync(); }
        catch (Exception e) when (e is not OperationCanceledException) { return Stop(InstallExit.Failed, InstallProblem.Of(e), FailureText.Of(e)); }
    }

    /// <summary>The handle that makes this the only run; null when it cannot be had, and why.</summary>
    private FileStream? Hold(out InstallProblem refused)
    {
        refused = InstallProblem.Busy;
        try
        {
            Directory.CreateDirectory(_paths.Data);
            return InstallLock.Take(_paths.LockFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            refused = InstallProblem.Failed($"{_paths.LockFile} cannot be opened: {FailureText.Of(e)}");
            return null;
        }
    }

    private async Task<int> ApplyAsync()
    {
        // A repair stages nothing, and the update's next run would meet the same refusal for ever.
        if (options.Mode != InstallMode.Repair && IsLocked()) return Refuse(InstallExit.CouldNotRun, InstallProblem.NeedsAdmin);
        var swap = new BinarySwap(_paths, target.Task, seams, Say);
        try { await swap.RepairAsync(); }
        catch (Exception e) when (e is not OperationCanceledException) { return Stop(InstallExit.Failed, InstallProblem.Of(e), $"what an interrupted installation left could not be repaired: {FailureText.Of(e)}"); }
        var (config, state) = Look();
        Say(state);
        if (options.Mode == InstallMode.Repair) return await RepairAsync(swap, config);
        if (Downgrade() is { } older) return Refuse(InstallExit.DowngradeRefused, older, "nothing was changed; --allow-downgrade installs this version all the same");
        var problems = Problems(config);
        if (problems.Count > 0) return Refuse(InstallExit.CouldNotRun, OneOf(problems));

        if (!File.Exists(_paths.Config))
        {
            seams.Files.WriteFile(_paths.Config, InstallConfig.Template.ToArray());
            Say($"wrote {_paths.Config}");
        }
        bool isFirst = !File.Exists(_paths.Exe), hadBin = Directory.Exists(_paths.Bin);
        if (Stage() is { } notStaged) return Stop(InstallExit.Failed, notStaged.Problem, notStaged.Message);
        // Before the swap: the new service's first notices are toasts only when the Start-menu shortcut names the app id already.
        // An update leaves out the ones the user deleted; a first installation, a silent one too, makes both.
        foreach (string line in seams.WriteShortcuts(_port, options.Mode != InstallMode.Attended && !isFirst)) Say(line);
        if (await swap.InstallAsync(Register, HealthyAsync) is { } failure)
        {
            if (!hadBin && !Directory.Exists(_paths.Bin)) RemoveShortcuts();
            return Stop(ExitOf(failure.Fault), failure.Problem, failure.Text);
        }
        Say($"the new version answers on port {_port}");
        return Finish(swap, config);
    }

    /// <summary>Nothing new is swapped in: the version that is there runs, and when it is this release the steps after the health check are done again.</summary>
    private async Task<int> RepairAsync(BinarySwap swap, InstallConfig config)
    {
        if (!File.Exists(_paths.Exe)) return Stop(InstallExit.Failed, InstallProblem.Failed($"there is no {_paths.Exe} to start: run the installation again"));
        var found = seams.Tasks.Read(target.Task);
        if (found is null) Register();
        else if (!found.Enabled) seams.Tasks.SetEnabled(target.Task, true);
        seams.Tasks.Start(target.Task);
        Say($"the task '{target.Task}' is enabled and started");
        if (BinarySwap.IsUnverified(_paths.Bin))
        {
            // With nothing to go back to, only its answer tells whether the version cut in its health check works.
            if (!await HealthyAsync()) return Stop(InstallExit.NoHealthAnswer, InstallProblem.Failed("the installed version did not answer the health check, and there is no previous one to put back"));
            swap.Accept();
        }
        if (!IsThisRelease())
        {
            swap.DeleteLeftovers();
            return Grant() is { } denied ? Warn(denied) : InstallExit.Done;
        }
        if (config.Problems.Count > 0) return Stop(InstallExit.Failed, InstallProblem.Failed(string.Join("; ", config.Problems)));
        return Finish(swap, config);
    }

    /// <summary>The steps of a version that passed. None undoes it: one that fails is named, and the others are done.</summary>
    private int Finish(BinarySwap swap, InstallConfig config)
    {
        var failed = new List<string>();
        swap.DeleteLeftovers();
        // Not before the new exe answered: the scripts forward to it, and an older one has not got what they call.
        try { CopyPowerMode(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed.Add($"the power-mode scripts were not copied to {_paths.PowerMode} ({FailureText.Of(e)})"); }
        RemoveOldVenv();
        if (File.Exists(Path.Combine(_paths.Data, "no-hibernate"))) Say("hibernation is off (no-hibernate is there)");
        if (seams.RegisterWake(config.WakeTask, target.UserSid) is { } noWake) failed.Add($"the wake task '{config.WakeTask}' was not registered ({noWake})");
        if (Grant() is { } denied) failed.Add(denied);
        if (seams.VersionOf(_paths.Exe) is { } version && seams.UpdateAppsEntry(version, _paths.Exe) is { } notSet) failed.Add($"the entry in Windows Settings > Apps was not updated ({notSet})");
        Say($"done: http://127.0.0.1:{_port}/");
        return failed.Count > 0 ? Warn(string.Join("; ", failed)) : InstallExit.Done;
    }

    // ---- what is there

    /// <summary>The configuration and the state of the task, which names the port to keep.</summary>
    private (InstallConfig Config, string State) Look()
    {
        var found = seams.Tasks.Read(target.Task);
        _port = options.Port ?? (found is null ? null : LogonTask.PortOf(found.Xml)) ?? new StationConfig().Port;
        string state = found switch
        {
            null => "missing",
            { Enabled: false } => "disabled",
            { State: ScheduledTaskState.Running } => "running",
            _ => "ready",
        };
        return (InstallConfig.Read(_paths), $"the task '{target.Task}' is {state}");
    }

    /// <summary>A folder that cannot be worked on, or an exe the swap would have to move or end: this very process.</summary>
    private InstallProblem? Misplaced()
    {
        if (!Path.IsPathFullyQualified(_paths.Data) || Path.GetDirectoryName(_paths.Data) is null) return InstallProblem.Failed($"'{_paths.Data}' is no folder to install into");
        string exe = RealPath.Of(target.ExePath);
        string data = RealPath.Of(_paths.Data);
        string[] own = [_paths.Bin, _paths.Staging, _paths.Previous, _paths.Bin + ".failed"];
        return own.Any(f => WindowsFolderProcesses.IsUnder(exe, RealPath.Of(f)) || WindowsFolderProcesses.IsUnder(exe, Path.Combine(data, Path.GetFileName(f))))
            ? InstallProblem.InPlace
            : null;
    }

    /// <summary>"Run as administrator" with another account's password: it would install for that account, whose desktop this is not.</summary>
    private bool IsOtherUser() => seams.SessionUser() is { } user && !string.Equals(user, target.UserSid, StringComparison.Ordinal);

    /// <summary>The logon task is there and this process may not change it: the swap could not stop the service.</summary>
    private bool IsLocked()
    {
        try { return seams.Tasks.Read(target.Task) is { } task && !seams.MayChange(task.Sddl); }
        catch (System.ComponentModel.Win32Exception e) when (TaskAccess.IsAccessDenied(e)) { return true; }
    }

    private InstallProblem? Downgrade()
    {
        if (options.AllowDowngrade || seams.VersionOf(_paths.Exe) is not { } installed || seams.VersionOf(target.ExePath) is not { } mine || installed <= mine) return null;
        return InstallProblem.Downgrade(installed);
    }

    private List<InstallProblem> Problems(InstallConfig config)
    {
        List<InstallProblem> problems = [.. config.Problems.Select(InstallProblem.Failed)];
        string exe = Path.Combine(target.ReleaseBin, InstallPaths.ExeName);
        string script = Path.Combine(target.ReleasePowerMode, "power-mode.ps1");
        if (!File.Exists(exe)) problems.Add(InstallProblem.Failed($"there is no {exe}"));
        if (!File.Exists(script)) problems.Add(InstallProblem.Failed($"there is no {script}: unpack the whole release"));
        else if (!IsReleaseSize()) problems.Add(InstallProblem.Failed($"{target.ReleaseBin} holds more than a release: start the exe from the folder the release was unpacked to"));
        if (seams.Ports.Find(_port) is { } owner && !IsInstalled(owner.ExePath))
            problems.Add(InstallProblem.PortTaken(_port, owner.ExePath.Length > 0 ? owner.ExePath : $"process {owner.Id}"));
        return problems;
    }

    private bool IsInstalled(string exe)
    {
        string bin = RealPath.Of(_paths.Bin);
        return new[] { InstallPaths.ExeName, InstallPaths.ServiceExeName }.Any(name => string.Equals(exe, Path.Combine(bin, name), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>All of the exe's folder is copied; an exe moved into a folder of other things must not take them along.</summary>
    private bool IsReleaseSize()
    {
        long size = 0;
        int files = 0;
        foreach (var file in new DirectoryInfo(target.ReleaseBin).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            size += file.Length;
            if (++files > UpdatePackage.MaxEntries || size > UpdatePackage.MaxUnpacked) return false;
        }
        return true;
    }

    private bool IsThisRelease()
    {
        string release = Path.Combine(target.ReleaseBin, InstallPaths.ExeName);
        return File.Exists(release) && Hash(release).AsSpan().SequenceEqual(Hash(_paths.Exe));
    }

    private static byte[] Hash(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        return SHA256.HashData(stream);
    }

    // ---- the steps

    /// <summary>The release into the staging folder, the service running on; null when it is there, else why not.</summary>
    private InstallProblemException? Stage()
    {
        try
        {
            seams.Files.DeleteFolder(_paths.Staging);   // what an earlier run left never reaches bin
            EnsureLiveServiceExe();
            seams.Files.CopyFolder(target.ReleaseBin, _paths.Staging);
            ServiceExe.Ensure(_paths.Staging, seams.Files);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            string text = $"the new version could not be copied to {_paths.Staging} ({FailureText.Of(e)}); the installed version was not touched";
            // Asked before the folder goes: which file of it is held.
            var problem = HeldFiles.ProblemOf(e, _paths.Staging) ?? InstallProblem.Of(e);
            // Half a copy on a full disk takes the room the service needs for its history.
            try { seams.Files.DeleteFolder(_paths.Staging); }
            catch (Exception stays) when (stays is IOException or UnauthorizedAccessException) { Say($"{_paths.Staging} was not removed ({FailureText.Of(stays)}); the next installation removes it"); }
            return new InstallProblemException(problem, text, e);
        }
    }

    /// <summary>A bin of before 2.0 has no service exe: put back by a failed swap, it would leave the task nothing to start.</summary>
    private void EnsureLiveServiceExe()
    {
        if (!File.Exists(_paths.Exe)) return;
        try { ServiceExe.Ensure(_paths.Bin, seams.Files); }
        catch (InvalidOperationException e) { Say(FailureText.Of(e)); }   // a damaged exe: this installation replaces it
    }

    private void Register() =>
        seams.Tasks.Register(target.Task, LogonTask.Xml(_paths, _port, target.UserSid, seams.Time.GetLocalNow()), seams.AccessList(target.UserSid));

    private Task<bool> HealthyAsync() => BoundedWait.UntilAsync(seams.Time, HealthLimit, HealthPoll, () => seams.Answers(_port));

    private void RemoveShortcuts()
    {
        foreach (var (path, why) in seams.RemoveShortcuts()) Say($"{path} could not be deleted ({why})");
    }

    private void CopyPowerMode()
    {
        Directory.CreateDirectory(_paths.PowerMode);
        foreach (string file in Directory.EnumerateFiles(target.ReleasePowerMode, "*.ps1")) seams.Files.CopyFile(file, Path.Combine(_paths.PowerMode, Path.GetFileName(file)));
    }

    /// <summary>The Python environment of 1.0.0, which nothing uses any more; that it stays is no failure.</summary>
    private void RemoveOldVenv()
    {
        string venv = Path.Combine(_paths.Data, ".venv");
        if (!Directory.Exists(venv)) return;
        try
        {
            seams.Files.DeleteFolder(venv);
            Say($"removed the Python environment of 1.0.0 ({venv})");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say($"{venv} of 1.0.0 was not removed ({FailureText.Of(e)}): delete it by hand"); }
    }

    /// <summary>
    /// The service disables and registers its own task for an update, and a task registered from an elevated process lets the
    /// user only read it. Null when the user has full control, else why not.
    /// </summary>
    private string? Grant() =>
        seams.GrantAccess(target.Task, target.UserSid) is { } denied ? $"you have no full control of the task '{target.Task}' ({denied}): run the installation once as administrator" : null;

    // ---- the answers

    private int ExitOf(SwapFault fault) => (options.Mode, fault) switch
    {
        (InstallMode.Attended, _) or (_, SwapFault.BeforeSwap) => InstallExit.Failed,
        (_, SwapFault.NoHealthAnswer) => InstallExit.NoHealthAnswer,
        _ => InstallExit.FailedAfterSwap,
    };

    private int DryRun()
    {
        foreach (string line in new BinarySwap(_paths, target.Task, seams, Say).Pending()) Say($"pending: {line}");
        var (config, state) = Look();
        Say(state);
        foreach (string step in options.Mode == InstallMode.Repair ? RepairSteps(config) : Steps(config)) Say($"would {step}");
        Say("dry run: nothing was changed");
        if (IsOtherUser()) return Refuse(InstallExit.Failed, InstallProblem.OtherUser);
        if (options.Mode == InstallMode.Repair) return InstallExit.Done;
        if (IsLocked()) return Refuse(InstallExit.Failed, InstallProblem.NeedsAdmin);
        if (Downgrade() is { } older) return Refuse(InstallExit.DowngradeRefused, older, "nothing was changed; --allow-downgrade installs this version all the same");
        var problems = Problems(config);
        return problems.Count > 0 ? Refuse(InstallExit.Failed, OneOf(problems)) : InstallExit.Done;
    }

    private IEnumerable<string> RepairSteps(InstallConfig config)
    {
        yield return $"enable and start the task '{target.Task}'; nothing new is swapped in";
        yield return $"when {_paths.Bin} holds this release and it passed the health check: copy the power-mode scripts and register the wake task '{config.WakeTask}' again";
    }

    private IEnumerable<string> Steps(InstallConfig config)
    {
        yield return File.Exists(_paths.Config) ? $"keep {_paths.Config} as it is" : $"write {_paths.Config}; the page finds the station";
        yield return $"copy {target.ReleaseBin} to {_paths.Staging}";
        yield return options.Mode == InstallMode.Attended ? "write the shortcuts on the Desktop and in the Start menu" : "write the shortcuts that exist";
        yield return $"swap, the only downtime (seconds): stop the task '{target.Task}', move {_paths.Bin} to {_paths.Previous} and {_paths.Staging} to {_paths.Bin}";
        yield return $"register the task '{target.Task}': {_paths.ServiceExe} --port {_port}, at sign-in and every 5 minutes, not elevated; start it and wait for http://127.0.0.1:{_port}/api/health";
        yield return $"remove {_paths.Previous} once the new version answers; with no answer put it back and start it";
        yield return $"copy the power-mode scripts to {_paths.PowerMode}";
        if (Directory.Exists(Path.Combine(_paths.Data, ".venv"))) yield return "remove the Python environment of 1.0.0";
        yield return $"register the wake task '{config.WakeTask}', disabled until the service sets its time";
        yield return $"give you full control of the task '{target.Task}'";
    }

    private void Say(string line) => output.WriteLine($"install: {line}");

    private static InstallProblem OneOf(List<InstallProblem> problems) => problems.Count == 1 ? problems[0] : InstallProblem.Failed(string.Join("; ", problems.Select(p => p.Sentence)));

    /// <summary>The problem on the last line; what happened in full, when a code says less than that, on the line before.</summary>
    private int Refuse(int exit, InstallProblem problem, string? text = null)
    {
        if (problem.Code == InstallProblem.FailedCode) problem = InstallProblem.Failed(text ?? problem.Sentence);
        else if (text is not null) error.WriteLine($"{Cli.ErrorPrefix}{text}");
        error.WriteLine(problem);
        return exit;
    }

    /// <summary>It is installed and runs; what did not work is named, and nothing is undone.</summary>
    private int Warn(string what)
    {
        error.WriteLine(InstallProblem.Warning(what));
        return InstallExit.InstalledWithWarning;
    }

    /// <summary>A failure past the checks: the user still gets the rights on the task.</summary>
    private int Stop(int exit, InstallProblem problem, string? text = null)
    {
        try
        {
            if (seams.Tasks.Read(target.Task) is not null && Grant() is { } denied) Say(denied);
        }
        catch (System.ComponentModel.Win32Exception e) { Say(FailureText.Of(e)); }
        return Refuse(exit, problem, text);
    }
}
