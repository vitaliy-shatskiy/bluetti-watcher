using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using BluettiWatcher.Io;
using static BluettiWatcher.Io.JsonFields;

namespace BluettiWatcher.Update;

/// <summary>
/// The service's side of an installer run: whether this installation can update itself, the request handed to the unpacked
/// release's <c>tools\update-run.ps1</c>, its result, and the folders it leaves. The scheduler is asked through pwsh,
/// windowless and time-bounded; nothing here changes a task but that script.
/// </summary>
internal sealed class UpdateInstaller(StationConfig config, IProcessRunner runner, Action<string> log, string? installRoot = null, string? processFolder = null)
{
    // the button does not act
    public const string NoPwsh = "no-pwsh";
    public const string PolicyRefuses = "policy-refuses";
    public const string TaskRights = "task-rights";
    public const string OtherFolder = "other-folder";
    // the installation, the version as the argument
    public const string Health = "health";
    public const string InstallerFailed = "installer-failed";
    public const string Interrupted = "interrupted";
    public const string Hung = "hung";
    public const string StepFailed = "step-failed";

    /// <summary>The logon task of the service, as install.ps1 names it.</summary>
    internal const string MainTask = "BluettiWatcher";
    /// <summary>The temporary task tools/update-run.ps1 registers and removes.</summary>
    internal const string TemporaryTask = "BluettiWatcherUpdate";
    internal static readonly TimeSpan AskLimit = TimeSpan.FromSeconds(30);
    /// <summary>The script flushes the unpacked release to disk before it registers the task.</summary>
    internal static readonly TimeSpan RegisterLimit = TimeSpan.FromMinutes(2);
    private const int MaxResult = 64 * 1024;
    private const int OldestPwsh = 7;

    private readonly string _data = Path.GetFullPath(config.DataDir);

    /// <summary>
    /// What update-run.ps1 left; <paramref name="Failure"/> is the problem code, null when the new version runs. A run
    /// cut before its installer began (<paramref name="Begun"/> false) says nothing about the version.
    /// </summary>
    internal sealed record Result(Version? To, string? Failure, bool Warning = false, bool Begun = true);

    /// <summary>What the releases are downloaded and unpacked into, a folder for each version.</summary>
    public string Folder => Path.Combine(_data, "update");
    private string RequestFile => Path.Combine(Folder, "request.json");
    private string ResultFile => Path.Combine(Folder, "result.json");

    public string PackageOf(Version version) => Path.Combine(UpdatePackage.FolderOf(Folder, version), "pkg");

    // ---- can it update itself

    /// <summary>install.ps1 works on one data directory and one bin: a process of another folder would update that one, not itself.</summary>
    public PageNote? WrongPlace()
    {
        string root = installRoot ?? Path.Combine(KnownFolders.LocalAppData, "bluetti-watcher");
        return Same(_data, root) && Same(processFolder ?? AppContext.BaseDirectory, Path.Combine(root, "bin"))
            ? null
            : new PageNote(OtherFolder, "this process does not run from the installed folder and its data directory");
    }

    private static bool Same(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Evaluates a task DACL (<c>$sddl</c>) against the caller's SIDs (<c>$mine</c>) in ACE order: skips inherit-only entries,
    /// expands generic rights as <c>tools/wake-task.ps1</c> does, respects <c>AccessDenied</c>, and requires <c>0x1F019F</c>
    /// (Windows Task Scheduler writes both <c>0x1F01FF</c> and <c>0x1F019F</c> for full control).
    /// </summary>
    internal static string RightsExpression => string.Join("; ",
        "$allow = 0L",
        "$deny = 0L",
        "foreach ($a in [Security.AccessControl.RawSecurityDescriptor]::new($sddl).DiscretionaryAcl) { if (($a.AceFlags -band 8) -ne 0 -or $mine -cnotcontains $a.SecurityIdentifier.Value) { continue }; $m = ([long][int]$a.AccessMask) -band 0xFFFFFFFFL; if ($m -band 0x10000000L) { $m = $m -bor 0x1F01FFL }; if ($m -band 0x80000000L) { $m = $m -bor 0x120089L }; if ($m -band 0x40000000L) { $m = $m -bor 0x120116L }; if ($m -band 0x20000000L) { $m = $m -bor 0x1200A0L }; if (\"$($a.AceType)\" -eq 'AccessDenied') { $deny = $deny -bor ($m -band (-bnot $allow)) } elseif (\"$($a.AceType)\" -eq 'AccessAllowed') { $allow = $allow -bor ($m -band (-bnot $deny)) } }",
        "\"rights $(if (($allow -band 0x1F019FL) -eq 0x1F019FL) { 'full' } else { 'no' })\"");

    /// <summary>
    /// One line per finding. The rights are read, never tried: the user needs full control in the task's access list, as
    /// install.ps1 gives it. Only the enabled groups of this process count, so an administrator's unelevated service is judged as a user.
    /// </summary>
    internal static string CheckScript(string task) => string.Join("; ",
        "$ErrorActionPreference = 'Stop'",
        "\"version $($PSVersionTable.PSVersion.Major)\"",
        "\"policy $(Get-ExecutionPolicy)\"",
        "$s = New-Object -ComObject Schedule.Service",
        "$s.Connect()",
        $"$t = $null; try {{ $t = $s.GetFolder('\\').GetTask('{task}') }} catch [IO.FileNotFoundException] {{ 'rights none'; exit 0 }} catch [UnauthorizedAccessException] {{ 'rights no'; exit 0 }}",
        "$id = [Security.Principal.WindowsIdentity]::GetCurrent()",
        "$mine = @($id.User.Value) + @($id.Groups | ForEach-Object Value)",
        "$sddl = $t.GetSecurityDescriptor(4)",
        RightsExpression);

    /// <summary>Why this installation cannot update itself, null = it can; <c>Known</c> false = the check itself gave no answer.</summary>
    public async Task<(bool Known, PageNote? Problem)> CheckAsync(CancellationToken ct)
    {
        if (WrongPlace() is { } place) return (true, place);
        ProcessResult r;
        try { r = await AskAsync(CheckScript(MainTask), ct); }
        catch (Win32Exception e) when (e.NativeErrorCode is 2 or 3)   // no such file, no such path
        {
            return (true, new PageNote(NoPwsh, "PowerShell 7 (pwsh) was not found"));
        }
        if (int.TryParse(Finding(r, "version"), CultureInfo.InvariantCulture, out int major) && major < OldestPwsh)
            return (true, new PageNote(NoPwsh, $"{config.PwshPath} is PowerShell {major}: 7 is needed"));
        if (Finding(r, "policy") is ("Restricted" or "AllSigned") and var policy)
            return (true, new PageNote(PolicyRefuses, $"the execution policy {policy} refuses the installer's script"));
        switch (Finding(r, "rights"))
        {
            case "full" or "none": return (true, null);   // none: no task yet, the installer registers it
            case "no": return (true, new PageNote(TaskRights, $"this user may not change the task {MainTask}: run install.ps1 -Apply in an elevated shell once"));
            default:
                log($"UPDATE - whether an update can be installed here is not known: {Last(r)}");
                return (false, null);
        }
    }

    private static string? Finding(ProcessResult r, string name) =>
        r.Lines.FirstOrDefault(l => l.StartsWith(name + " ", StringComparison.Ordinal))?[(name.Length + 1)..].Trim();

    private Task<ProcessResult> AskAsync(string script, CancellationToken ct) =>
        runner.RunAsync(config.PwshPath, ["-NoProfile", "-NonInteractive", "-Command", script], AskLimit, ct);

    private static string Last(ProcessResult r) => r.TimedOut ? "timed out" : $"exit {r.ExitCode}: {(r.Lines.Count > 0 ? r.Lines[^1] : "no output")}";

    // ---- the temporary task

    internal static string TaskScript(string task) => string.Join("; ",
        "$ErrorActionPreference = 'Stop'",
        "$s = New-Object -ComObject Schedule.Service",
        "$s.Connect()",
        $"try {{ $t = $s.GetFolder('\\').GetTask('{task}'); \"task $(if ($t.State -in 2, 4) {{ 'running' }} else {{ 'idle' }})\" }} catch [IO.FileNotFoundException] {{ 'task none' }}");   // 2 queued, 4 running

    /// <summary>The temporary task now; <see cref="UpdateTaskState.Unknown"/> when the scheduler gave no answer.</summary>
    public async Task<UpdateTaskState> TaskStateAsync(CancellationToken ct)
    {
        ProcessResult r;
        try { r = await AskAsync(TaskScript(TemporaryTask), ct); }
        catch (Win32Exception e)
        {
            log($"UPDATE - {config.PwshPath} did not start: {e.Message}");
            return UpdateTaskState.Unknown;
        }
        switch (Finding(r, "task"))
        {
            case "running": return UpdateTaskState.Running;
            case "idle": return UpdateTaskState.Idle;
            case "none": return UpdateTaskState.None;
            default:
                log($"UPDATE - whether the task {TemporaryTask} exists is not known: {Last(r)}");
                return UpdateTaskState.Unknown;
        }
    }

    // ---- the hand-over

    /// <summary>
    /// The request for update-run.ps1, an old result removed first: it would be read as this run's. Throws IOException /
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
    /// Null: not known, the task may have taken the request; its result or its absence tells.
    /// </summary>
    public async Task<bool?> StartAsync(Version version, CancellationToken ct)
    {
        string script = Path.Combine(PackageOf(version), "tools", "update-run.ps1");
        string why;
        try
        {
            var r = await runner.RunAsync(config.PwshPath, ["-NoProfile", "-NonInteractive", "-File", script, "-Register"], RegisterLimit, ct);
            if (r.ExitCode == 0 && !r.TimedOut) return true;
            why = Last(r);
        }
        catch (Win32Exception e) { why = e.Message; }
        bool dropped = TakeBackRequest();
        log($"UPDATE - the installer of {version} {(dropped ? "was not started" : "may not have started")}: {why}");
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
