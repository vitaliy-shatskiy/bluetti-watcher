using System.ComponentModel;
using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Install;

/// <summary>
/// The staged version goes live, or the last one that worked comes back. One object for one run, under <see cref="InstallLock"/>.
/// <list type="bullet">
/// <item>The logon task is disabled before it is stopped: its triggers would start the old exe again in mid-swap. The swap
/// then waits, bounded, until nothing runs from bin and none of its files is held.</item>
/// <item>The swap is two renames on one volume: bin -> bin.old, bin.new -> bin.</item>
/// <item>A bin that has not passed the health check carries <see cref="InstallPaths.UnverifiedName"/>; bin.old is the last
/// version that passed and is never deleted while bin carries the mark: the next run puts it back first.</item>
/// <item>A task disabled here is enabled again on every way out. While it is disabled the marker lies beside bin, so a run
/// after a power loss enables it. A task the user disabled has no marker and stays as it is.</item>
/// </list>
/// </summary>
internal sealed class BinarySwap(InstallPaths paths, string task, InstallSeams seams, Action<string> log)
{
    private static readonly TimeSpan BusyLimit = TimeSpan.FromSeconds(30), BusyPoll = TimeSpan.FromMilliseconds(500);
    /// <summary>An antivirus reads each new file for a few seconds, and a folder with an open file can be neither renamed nor deleted.</summary>
    private static readonly TimeSpan HeldLimit = TimeSpan.FromSeconds(15), HeldPoll = TimeSpan.FromMilliseconds(250);

    private readonly string _failed = paths.Bin + ".failed";
    private bool _holdsDisabled;
    /// <summary>The task was enabled when found, or this run registered it.</summary>
    private bool _mustEnable;
    private bool _swapped;
    /// <summary>What an ended run leaves the user with: the previous version in its place, or something that needs a hand.</summary>
    private bool _previousIsBack, _needsAHand;
    /// <summary>A first installation that failed is gone again.</summary>
    private bool _removed;

    private IScheduledTasks Tasks => seams.Tasks;

    public static bool IsUnverified(string bin) => File.Exists(Path.Combine(bin, InstallPaths.UnverifiedName));

    // ---- what an interrupted run left

    /// <summary>What an interrupted run left, a line each; reads only.</summary>
    public IEnumerable<string> Pending()
    {
        if (File.Exists(paths.DisabledTaskMarker)) yield return $"an interrupted installation left the task '{task}' disabled: it is enabled and started first";
        if (!Directory.Exists(paths.Previous)) yield break;
        if (!Directory.Exists(paths.Bin)) yield return $"an interrupted installation left no {paths.Bin}: {paths.Previous} is put back first";
        else if (IsUnverified(paths.Bin)) yield return $"{paths.Bin} never passed the health check: {PreviousName()} is put back first";
    }

    /// <summary>Puts right what an interrupted run left, before anything else; true when something was repaired. Throws when it cannot.</summary>
    public async Task<bool> RepairAsync()
    {
        bool did = false;
        bool hasTask = Tasks.Read(task) is not null;
        try
        {
            if (Directory.Exists(paths.Previous))
            {
                if (!Directory.Exists(paths.Bin))
                {
                    await MoveAsync(paths.Previous, paths.Bin);
                    DeleteLeftover(_failed);
                    log($"an interrupted swap is repaired: {paths.Previous} is {paths.Bin} again");
                    did = true;
                }
                else if (IsUnverified(paths.Bin))
                {
                    string previous = PreviousName();
                    await PutPreviousBackAsync(hasTask);
                    log($"{paths.Bin} had never passed the health check: {previous} is back");
                    did = true;
                }
            }
        }
        finally
        {
            if (File.Exists(paths.DisabledTaskMarker))
            {
                if (hasTask) EnableAfterInterruption();
                else seams.Files.DeleteFile(paths.DisabledTaskMarker);
                did = true;
            }
        }
        return did;
    }

    private void EnableAfterInterruption()
    {
        EnableTask();
        bool runnable = File.Exists(paths.Exe);
        if (runnable) Tasks.Start(task);
        log($"the task '{task}' is enabled{(runnable ? " and started" : $", not started (no exe in {paths.Bin})")}: an installation had left it disabled");
    }

    /// <summary>What bin.old is called: it passed the health check unless it carries the mark itself.</summary>
    private string PreviousName() => IsUnverified(paths.Previous) ? "the previous version (it never passed the health check either)" : "the last version that passed the health check";

    // ---- the swap

    /// <summary>
    /// The swap, the registration, the start and the health check; null when the new version passed. On a failure the last
    /// version that worked is back where that was possible.
    /// </summary>
    public async Task<SwapFailure?> InstallAsync(Action register, Func<Task<bool>> healthy)
    {
        ArgumentNullException.ThrowIfNull(register);
        ArgumentNullException.ThrowIfNull(healthy);
        if (!File.Exists(Path.Combine(paths.Staging, InstallPaths.ExeName))) return Failure(SwapFault.BeforeSwap, null, $"no {InstallPaths.ExeName} in {paths.Staging}; nothing was changed");
        var found = Tasks.Read(task);
        bool hadBin = Directory.Exists(paths.Bin);
        _mustEnable = found is { Enabled: true };
        try
        {
            SwapFault fault;
            string why;
            InstallProblem? problem = null;
            try
            {
                await SwapInAsync(found is not null, hadBin);
                if (_holdsDisabled) EnableTask();
                register();
                _mustEnable = true;
                Tasks.Start(task);
                if (await healthy())
                {
                    MarkPassed();
                    return null;
                }
                (fault, why) = (SwapFault.NoHealthAnswer, "the new version did not answer the health check");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                (fault, why, problem) = (_swapped ? SwapFault.AfterSwap : SwapFault.BeforeSwap, FailureText.Of(e), InstallProblem.Of(e));
            }
            string text = $"{why}; {await WayBackAsync(hadBin)}";
            if (fault == SwapFault.NoHealthAnswer && _previousIsBack) problem = InstallProblem.NoAnswer;
            if (fault == SwapFault.NoHealthAnswer && _removed) problem = InstallProblem.NoAnswerRemoved;
            return Failure(fault, _needsAHand ? null : problem, text);
        }
        finally
        {
            // The last net: a service left disabled is dead through a power cut.
            if (_holdsDisabled && _mustEnable) EnableAtLast();
        }
    }

    /// <summary>A code tells the user that the PC is as it was before; where it is not, or none fits, the whole text is the problem.</summary>
    private static SwapFailure Failure(SwapFault fault, InstallProblem? problem, string text) => new(fault, problem ?? InstallProblem.Failed(text), text);

    private async Task SwapInAsync(bool hasTask, bool hadBin)
    {
        // Before the downtime: the flush takes as long as the disk needs.
        seams.Files.WriteFile(Path.Combine(paths.Staging, InstallPaths.UnverifiedName), "these files have not passed the health check yet"u8.ToArray());
        foreach (string file in seams.Files.Flush(paths.Staging)) log($"not flushed to the disk: {file}");
        if (hasTask)
        {
            if (_mustEnable) DisableTask();
            Tasks.Stop(task);
            log($"the task '{task}' is stopped: the downtime starts");
        }
        if (hadBin) await FreeBinAsync();
        // A bin that never passed is thrown away; bin.old, the last version that passed, stays.
        bool keepPrevious = hadBin && IsUnverified(paths.Bin) && Directory.Exists(paths.Previous);
        string aside = keepPrevious ? _failed : paths.Previous;
        if (hadBin)
        {
            await DeleteAsync(aside);
            await MoveAsync(paths.Bin, aside);
        }
        try { await MoveAsync(paths.Staging, paths.Bin); }
        catch (InstallProblemException e) when (hadBin)
        {
            try { await MoveAsync(aside, paths.Bin); }
            catch (InstallProblemException back) { throw new InstallProblemException($"{e.Message}, and {back.Message}", e); }
            throw;
        }
        _swapped = true;
        if (keepPrevious) DeleteLeftover(_failed);
        log($"the new version is in {paths.Bin}{(Directory.Exists(paths.Previous) ? $", {PreviousName()} waits in {paths.Previous}" : "")}");
    }

    /// <summary>Only now is bin the version to keep, and bin.old goes.</summary>
    private void MarkPassed()
    {
        try { seams.Files.DeleteFile(Path.Combine(paths.Bin, InstallPaths.UnverifiedName)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log($"{paths.Bin} could not be marked as passed ({FailureText.Of(e)}); {paths.Previous} is kept and the next installation puts it back");
            return;
        }
        DeleteLeftover(paths.Previous);
    }

    // ---- the way back

    /// <summary>After a failure: the previous version back in bin and the task as it has to be. Returns what runs now.</summary>
    private async Task<string> WayBackAsync(bool hadBin)
    {
        bool hasTask = Ask(t => t is not null);
        if (_swapped && !hadBin) return await TakeAwayAsync();
        string now, trouble = "";
        if (!_swapped) now = hadBin ? "nothing was swapped, the previous version stays" : "nothing was installed";
        else if (!Directory.Exists(paths.Previous)) now = "there is no previous version to put back, the new one stays";
        else
        {
            try
            {
                await PutPreviousBackAsync(hasTask);
                _previousIsBack = true;
                now = "the previous version is back";
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _needsAHand = true;
                trouble = $"the way back failed too ({FailureText.Of(e)}): ";
                now = $"{trouble}the new version stays, the previous one is in {paths.Previous}";
            }
        }
        // What is on the disk has the last word: a second fault can leave no bin at all.
        bool runnable = File.Exists(paths.Exe);
        if (!runnable && (hadBin || _swapped))
        {
            _needsAHand = true;
            now = $"{trouble}NO program is in {paths.Bin}: run the installation again"
                + (Directory.Exists(paths.Previous) ? $", it first puts back the last version that ran (by hand: rename {paths.Previous} to {Path.GetFileName(paths.Bin)})" : "");
        }
        return now + (hasTask && _mustEnable ? RestartTask(runnable) : "");
    }

    /// <summary>A first installation that failed leaves no program: nobody has an entry in Windows Settings to remove it by.</summary>
    private async Task<string> TakeAwayAsync()
    {
        try
        {
            Tasks.Delete(task);   // first: its triggers would start the program again
            _holdsDisabled = _mustEnable = false;
            seams.Files.DeleteFile(paths.DisabledTaskMarker);
            await FreeBinAsync();
            await DeleteAsync(paths.Bin);
            _removed = true;
            return "it was removed again, nothing is installed";
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _needsAHand = true;
            return $"it could not be removed again ({FailureText.Of(e)}): run the installation again, or delete {paths.Bin}";
        }
    }

    private string RestartTask(bool runnable)
    {
        try
        {
            if (_holdsDisabled) EnableTask();
            if (!runnable) return $"; the task '{task}' is enabled and has nothing to run until then";
            Tasks.Start(task);
            return $"; the task '{task}' is enabled and started";
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _needsAHand = true;
            return $"; the task '{task}' could not be started ({FailureText.Of(e)})";
        }
    }

    private async Task PutPreviousBackAsync(bool hasTask)
    {
        if (hasTask && Ask(t => t is { Enabled: true })) DisableTask();
        if (hasTask) Tasks.Stop(task);
        await FreeBinAsync();
        await DeleteAsync(_failed);
        await MoveAsync(paths.Bin, _failed);
        try { await MoveAsync(paths.Previous, paths.Bin); }
        catch (InstallProblemException)
        {
            await MoveAsync(_failed, paths.Bin);
            throw;
        }
        DeleteLeftover(_failed);
    }

    // ---- the task

    /// <summary>On the way back a read that fails must not keep the good version out: the task is then taken as there and enabled.</summary>
    private bool Ask(Func<ScheduledTaskInfo?, bool> question)
    {
        try { return question(Tasks.Read(task)); }
        catch (Win32Exception e)
        {
            log($"the task '{task}' could not be read ({FailureText.Of(e)}); it is taken as there and enabled");
            return true;
        }
    }

    private void DisableTask()
    {
        _holdsDisabled = _mustEnable = true;
        // The marker first, and on the disk: a disabled task without it would stay disabled for good.
        if (!File.Exists(paths.DisabledTaskMarker)) seams.Files.WriteFile(paths.DisabledTaskMarker, "the installer disabled the logon task for a swap; the next installation enables and starts it"u8.ToArray());
        Tasks.SetEnabled(task, false);
    }

    private void EnableTask()
    {
        Tasks.SetEnabled(task, true);
        _holdsDisabled = false;
        try { seams.Files.DeleteFile(paths.DisabledTaskMarker); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log($"the task '{task}' is enabled; its marker {paths.DisabledTaskMarker} was not removed ({FailureText.Of(e)}), the next installation removes it");
        }
    }

    private void EnableAtLast()
    {
        try
        {
            EnableTask();
            if (File.Exists(paths.Exe)) Tasks.Start(task);
        }
        catch (Exception e) when (e is not OperationCanceledException) { log($"the task '{task}' is still DISABLED ({FailureText.Of(e)}): run the installation again"); }
    }

    // ---- the folders

    /// <summary>Ends what runs from bin and waits until nothing does and no file is held; throws naming what stays.</summary>
    private async Task FreeBinAsync()
    {
        string bin = RealPath.Of(paths.Bin);
        seams.Processes.Kill(bin);
        List<string> running = [];
        IReadOnlyList<string> held = [];
        bool free = await BoundedWait.UntilAsync(seams.Time, BusyLimit, BusyPoll, () =>
        {
            running = Running(bin);
            held = HeldFiles.In(bin, SearchOption.TopDirectoryOnly);
            return Task.FromResult(running.Count + held.Count == 0);
        });
        if (free) return;
        string busy = string.Join("; ", new[] { Named("running", running), Named("held open", held) }.Where(s => s.Length > 0));
        throw new InstallProblemException(InstallProblem.FileHeld(string.Join(", ", running.Concat(held))), $"{paths.Bin} is still in use after {BusyLimit.TotalSeconds:0} s ({busy})");
    }

    private static string Named(string what, IReadOnlyList<string> names) => names.Count > 0 ? $"{what}: {string.Join(", ", names)}" : "";

    private List<string> Running(string bin)
    {
        try { return [.. seams.Processes.List(bin).Select(p => $"{Path.GetFileNameWithoutExtension(p.ExePath)} (pid {p.Id})")]; }
        catch (Win32Exception e) { throw new InstallProblemException($"the running programs cannot be listed ({FailureText.Of(e)})", e); }
    }
    private Task MoveAsync(string from, string to) => RetryAsync(() => seams.Files.MoveFolder(from, to), from, $"{from} could not be moved to {to}");

    private Task DeleteAsync(string folder) => RetryAsync(() => seams.Files.DeleteFolder(folder), folder, $"{folder} could not be deleted");

    private async Task RetryAsync(Action change, string folder, string failure)
    {
        Exception? refused = null;
        bool done = await BoundedWait.UntilAsync(seams.Time, HeldLimit, HeldPoll, () =>
        {
            try { change(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                refused = e;
                return Task.FromResult(false);
            }
            return Task.FromResult(true);
        });
        if (done) return;
        string text = $"{failure} ({FailureText.Of(refused!)})";   // not done = it was refused
        throw new InstallProblemException(HeldFiles.ProblemOf(refused!, folder) ?? InstallProblem.Failed(text), text, refused);
    }

    private void DeleteLeftover(string folder)
    {
        try { seams.Files.DeleteFolder(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"{folder} was not removed ({FailureText.Of(e)}); the next installation removes it"); }
    }

    /// <summary>What ended runs left beside a bin that passed the health check.</summary>
    public void DeleteLeftovers()
    {
        if (!File.Exists(paths.Exe) || IsUnverified(paths.Bin)) return;
        foreach (string folder in new[] { paths.Staging, _failed, paths.Previous }) DeleteLeftover(folder);
    }

    /// <summary>Marks a bin that answered the health check after all: a first installation cut in its health check.</summary>
    public void Accept() => MarkPassed();
}
