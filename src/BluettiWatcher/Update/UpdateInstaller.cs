using System.ComponentModel;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using BluettiWatcher.Install;
using BluettiWatcher.Install.Windows;
using BluettiWatcher.Io;
using static BluettiWatcher.Io.JsonFields;

namespace BluettiWatcher.Update;

/// <summary>
/// The service's side of an installer run: whether this installation can update itself, the request handed to the unpacked
/// release's own exe (<see cref="UpdateRun"/>), its result, and the folders it leaves. Nothing here changes a task but that exe.
/// </summary>
internal sealed class UpdateInstaller(StationConfig config, IProcessRunner runner, Action<string> log, string? installRoot = null, string? processFolder = null, IScheduledTasks? tasks = null)
{
    // the button does not act
    public const string TaskRights = "task-rights";
    public const string OtherFolder = "other-folder";
    // the installation, the version as the argument
    public const string Health = "health";
    public const string InstallerFailed = "installer-failed";
    public const string Interrupted = "interrupted";
    public const string Hung = "hung";
    public const string StepFailed = "step-failed";

    /// <summary>The logon task of the service, as the installer names it.</summary>
    internal const string MainTask = "BluettiWatcher";
    /// <summary>The temporary task <see cref="UpdateRun"/> registers and removes.</summary>
    internal const string TemporaryTask = "BluettiWatcherUpdate";
    internal const string FolderName = "update";
    internal const string RequestName = "request.json";
    internal const string ResultName = "result.json";
    private static readonly TimeSpan AskLimit = TimeSpan.FromSeconds(30);
    /// <summary>The command flushes the unpacked release to disk before it registers the task.</summary>
    internal static readonly TimeSpan RegisterLimit = TimeSpan.FromMinutes(2);
    private const int MaxResult = 64 * 1024;
    private const int AccessDenied = 5;   // ERROR_ACCESS_DENIED

    private readonly string _data = Path.GetFullPath(config.DataDir);
    private readonly IScheduledTasks _tasks = tasks ?? new WindowsScheduledTasks();

    /// <summary>
    /// What the run left; <paramref name="Failure"/> is the problem code, null when the new version runs. A run
    /// cut before its installer began (<paramref name="Begun"/> false) says nothing about the version.
    /// </summary>
    internal sealed record Result(Version? To, string? Failure, bool Warning = false, bool Begun = true);

    /// <summary>What the releases are downloaded and unpacked into, a folder for each version.</summary>
    public string Folder => Path.Combine(_data, FolderName);
    private string RequestFile => Path.Combine(Folder, RequestName);
    private string ResultFile => Path.Combine(Folder, ResultName);

    public string PackageOf(Version version) => Path.Combine(UpdatePackage.FolderOf(Folder, version), "pkg");

    // ---- can it update itself

    /// <summary>The installer works on one data directory and one bin: a process of another folder would update that one, not itself.</summary>
    public PageNote? WrongPlace()
    {
        string root = installRoot ?? Path.Combine(KnownFolders.LocalAppData, "bluetti-watcher");
        return Same(_data, root) && Same(processFolder ?? AppContext.BaseDirectory, Path.Combine(root, "bin"))
            ? null
            : new PageNote(OtherFolder, "this process does not run from the installed folder and its data directory");
    }

    internal static bool Same(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether an access list gives these accounts full control, as the installer gives it to the user. It is read, never
    /// tried. Only the enabled groups of this process count, so an administrator's unelevated service is judged as a user.
    /// </summary>
    internal static bool HasFullControl(string sddl, IReadOnlySet<string> accounts)
    {
        const int fullControl = 0x1F01FF, genericAll = 0x10000000;
        int mask = 0;
        if (new RawSecurityDescriptor(sddl).DiscretionaryAcl is not { } list) return false;
        foreach (var entry in list)
        {
            if (entry is CommonAce { AceType: AceType.AccessAllowed } allowed && accounts.Contains(allowed.SecurityIdentifier.Value)) mask |= allowed.AccessMask;
        }
        return (mask & fullControl) == fullControl || (mask & genericAll) != 0;
    }

    private static HashSet<string> MyAccounts()
    {
        using var me = WindowsIdentity.GetCurrent();
        return [.. new IdentityReference?[] { me.User }.Concat(me.Groups ?? []).OfType<SecurityIdentifier>().Select(s => s.Value)];
    }

    /// <summary>Why this installation cannot update itself, null = it can; <c>Known</c> false = the check itself gave no answer.</summary>
    public async Task<(bool Known, PageNote? Problem)> CheckAsync(CancellationToken ct)
    {
        if (WrongPlace() is { } place) return (true, place);
        try
        {
            // No task yet: the installer registers it.
            if (await AskAsync(MainTask, ct) is not { } task || HasFullControl(task.Sddl, MyAccounts())) return (true, null);
        }
        catch (Win32Exception e) when (e.NativeErrorCode == AccessDenied) { _ = e; /* it may not even be read */ }
        catch (Exception e) when (NoAnswer(e))
        {
            log($"UPDATE - whether an update can be installed here is not known: {e.Message}");
            return (false, null);
        }
        return (true, new PageNote(TaskRights, $"this user may not change the task {MainTask}: install the release by hand once, from an elevated shell"));
    }

    /// <summary>The scheduler's call is synchronous: on a thread of its own, and one that hangs holds nobody up.</summary>
    private Task<ScheduledTaskInfo?> AskAsync(string task, CancellationToken ct) => Task.Run(() => _tasks.Read(task), ct).WaitAsync(AskLimit, ct);

    private static bool NoAnswer(Exception e) => e is Win32Exception or TimeoutException or InvalidOperationException or ArgumentException;

    // ---- the temporary task

    /// <summary>The temporary task now; <see cref="UpdateTaskState.Unknown"/> when the scheduler gave no answer.</summary>
    public async Task<UpdateTaskState> TaskStateAsync(CancellationToken ct)
    {
        try
        {
            return (await AskAsync(TemporaryTask, ct))?.State switch
            {
                null => UpdateTaskState.None,
                ScheduledTaskState.Queued or ScheduledTaskState.Running => UpdateTaskState.Running,
                _ => UpdateTaskState.Idle,
            };
        }
        catch (Exception e) when (NoAnswer(e))
        {
            log($"UPDATE - whether the task {TemporaryTask} exists is not known: {e.Message}");
            return UpdateTaskState.Unknown;
        }
    }

    // ---- the hand-over

    /// <summary>
    /// The request for the run, an old result removed first: it would be read as this run's. Throws IOException /
    /// UnauthorizedAccessException.
    /// </summary>
    public void WriteRequest(Version from, Version version, bool automatic, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(version);
        Directory.CreateDirectory(Folder);
        File.Delete(ResultFile);
        AtomicJsonFile.Write(RequestFile, w =>
        {
            w.WriteStartObject();
            w.WriteString("version", version.ToString());
            w.WriteString("from", from.ToString());
            w.WriteNumber("port", config.Port);
            w.WriteBoolean("auto", automatic);
            w.WriteString("requestedAt", now.UtcDateTime);
            w.WriteEndObject();
        });
    }

    /// <summary>
    /// Registers and starts the temporary task. True: it runs. False: it did not and will not, the request is taken back.
    /// Null: not known, the task may have taken the request; its result or its absence tells. The unpacked release is compared
    /// with the signed zip once more, and its exe is held unchanged from then until it ran.
    /// </summary>
    public async Task<bool?> StartAsync(ReleaseManifest release, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(release);
        string package = PackageOf(release.Version), exe = Path.Combine(package, "bin", InstallPaths.ExeName);
        string why;
        try
        {
            using var held = File.OpenRead(exe);   // from here on nobody writes, renames or deletes it
            if (await UpdatePackage.DifferenceAsync(UpdatePackage.ZipOf(Folder, release), release, package, ct) is { } changed) why = changed;
            else
            {
                var r = await runner.RunAsync(exe, ["--update-register"], RegisterLimit, ct);
                if (r.ExitCode == 0 && !r.TimedOut) return true;
                why = r.TimedOut ? "timed out" : $"exit {r.ExitCode}: {(r.Lines.Count > 0 ? r.Lines[^1] : "no output")}";
            }
        }
        catch (Exception e) when (e is Win32Exception or InvalidDataException or IOException or UnauthorizedAccessException) { why = e.Message; }
        bool dropped = TakeBackRequest();
        log($"UPDATE - the installer of {release.Version} {(dropped ? "was not started" : "may not have started")}: {why}");
        return dropped ? false : null;
    }

    /// <summary>
    /// False when the request is not there any more (the task has it) or cannot be moved. The task takes it by a rename too,
    /// so only one of the two gets it.
    /// </summary>
    public bool TakeBackRequest()
    {
        string mine = RequestFile + ".dropped";
        try { File.Move(RequestFile, mine, overwrite: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        try { File.Delete(mine); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"UPDATE - {mine} stays ({e.GetType().Name})"); }
        return true;
    }

    // ---- the return

    /// <summary>The result of the last run; null when there is none or it cannot be read now. One that is no result is removed.</summary>
    public Result? ReadResult()
    {
        try
        {
            var file = new FileInfo(ResultFile);
            if (!file.Exists) return null;
            if (file.Length <= MaxResult && Parse(File.ReadAllBytes(ResultFile)) is { } result) return result;
            log("UPDATE - result.json is not a result: removed");
            File.Delete(ResultFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"UPDATE - result.json cannot be read ({e.GetType().Name})"); }
        return null;
    }

    public void RemoveResult()
    {
        try { if (File.Exists(ResultFile)) File.Delete(ResultFile); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"UPDATE - result.json cannot be removed ({e.GetType().Name})"); }
    }

    private static Result? Parse(byte[] json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            _ = Version.TryParse(Text(root, "to"), out var to);
            return Text(root, "outcome") switch
            {
                "updated" => new Result(to, null, Warning: Text(root, "warning") is not null),
                // A request that was too old when the task found it.
                "unchanged" when Text(root, "reason") is Interrupted => new Result(to, Interrupted, Begun: false),
                "rolled-back" or "unchanged" or "repaired" => new Result(to, Text(root, "reason") is (Health or Hung or Interrupted) and var reason ? reason : InstallerFailed),
                _ => null,
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }   // the second: a string that is no valid text
    }


    // ---- the folders

    /// <summary>The zip and update.json of a version are there; what they hold is judged by whoever uses them.</summary>
    public bool HasZip(Version version)
    {
        string folder = UpdatePackage.FolderOf(Folder, version);
        return File.Exists(Path.Combine(folder, UpdatePackage.UpdateJsonName)) && Directory.EnumerateFiles(folder, "*.zip").Any();
    }

    /// <summary>
    /// What ended updates left: the folder of every version but the running one, and of that its package, or all of it once
    /// the admin broker does not need its zip. Only folders named exactly like a version are this program's.
    /// </summary>
    public IReadOnlyList<string> Leftovers(Version running, bool brokerDone)
    {
        if (!Directory.Exists(Folder)) return [];
        var left = new List<string>();
        foreach (string folder in Directory.EnumerateDirectories(Folder))
        {
            string name = Path.GetFileName(folder);
            if (!Version.TryParse(name, out var v) || v is not { Build: >= 0, Revision: < 0 } || !string.Equals(v.ToString(), name, StringComparison.Ordinal)) continue;
            if (v != running || brokerDone) left.Add(folder);
            else if (Directory.Exists(PackageOf(v))) left.Add(PackageOf(v));
        }
        return left;
    }

    /// <summary>Not while the temporary task exists: it runs from one of these folders.</summary>
    public void Remove(IReadOnlyList<string> leftovers)
    {
        ArgumentNullException.ThrowIfNull(leftovers);
        foreach (string folder in leftovers)
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"UPDATE - {folder} stays ({e.GetType().Name})"); }
        }
    }
}
