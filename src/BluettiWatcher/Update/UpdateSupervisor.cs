using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using BluettiWatcher.Install;
using BluettiWatcher.Io;

namespace BluettiWatcher.Update;

/// <summary>
/// Installs the release this exe lies in from the temporary task, and repairs an update that a power loss cut. One run:
/// <list type="number">
/// <item>request.json of this version is renamed to running.json, so it is used once, and the installer installs. Without one
/// it only repairs: it puts the last version that passed back, or finishes the steps after the health check. A request older
/// than 10 minutes, or than the start of Windows, installs nothing: an update needs the mains, and after a power loss this
/// run cannot ask the station for it.</item>
/// <item>The installer is a child process. It ends itself at its limit; one that does not is ended after 4 minutes with every
/// process it started. The next run repairs.</item>
/// <item>Once the logon task is enabled and bin holds an exe that passed the health check: result.json, then the temporary
/// task goes. Until then it stays and runs again.</item>
/// </list>
/// result.json: <c>{ "outcome", "from", "to", "reason", "warning" }</c>, read by the service (<see cref="UpdateInstaller.ReadResult"/>),
/// the one of an older version after a way back included.
/// </summary>
internal sealed class UpdateSupervisor(UpdateRunPaths paths, UpdateRunPorts ports, TextWriter output)
{
    /// <summary>The update is over, or the task is registered and started.</summary>
    public const int Done = 0;
    /// <summary>The next run goes on, or the registration was refused.</summary>
    public const int NotYet = 1;
    public const int CouldNotRun = 2;

    // the outcomes
    /// <summary>The new version runs.</summary>
    private const string Updated = "updated";
    /// <summary>It was swapped in, then the old version was put back.</summary>
    private const string RolledBack = "rolled-back";
    /// <summary>It was never swapped in.</summary>
    private const string Unchanged = "unchanged";
    /// <summary>A cut or ended run was put right, the old version runs.</summary>
    private const string Repaired = "repaired";

    internal const int MaxLog = 1024 * 1024;
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);
    /// <summary>The clock was set back a little since. A request further ahead says nothing about its age.</summary>
    private static readonly TimeSpan MaxAhead = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();

    // ---- the service's call

    public int Register()
    {
        try
        {
            if (Read(paths.Request)?.Version != paths.Version)
            {
                output.WriteLine($"update-run: REFUSED: {paths.Request} is no request for {paths.Version}");
                return NotYet;
            }
            // A power loss right after this must not leave the task with an empty release.
            foreach (string file in Directory.EnumerateFiles(paths.Package, "*", SearchOption.AllDirectories)) Flush(file);
            Flush(paths.Request);
            string xml = UpdateTaskXml.Create(paths.Exe, paths.Install.Data, ports.UserSid, ports.Time.GetLocalNow().AddMinutes(1)), access = ports.Access();
            try
            {
                ports.Tasks.Register(ports.TemporaryTask, xml, access);
                ports.Tasks.Start(ports.TemporaryTask);
            }
            catch (Win32Exception e)
            {
                output.WriteLine($"update-run: REFUSED: the task '{ports.TemporaryTask}' was not registered and started: {e.Message}");
                // Registered but not started: its trigger would install what the service reports as refused.
                ports.Tasks.Delete(ports.TemporaryTask);
                return NotYet;
            }
            output.WriteLine($"update-run: the task '{ports.TemporaryTask}' is registered and started");
            return Done;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            output.WriteLine($"update-run: COULD NOT RUN: {e.GetType().Name}: {e.Message}");
            return CouldNotRun;
        }
    }

    /// <summary>Written through to the disk. The service did it when it unpacked the release, so a file that cannot be opened is a line only.</summary>
    private void Flush(string path)
    {
        // This exe: Windows opens a running one for nobody to write.
        if (string.Equals(path, paths.Exe, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            file.Flush(flushToDisk: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { output.WriteLine($"update-run: {path} was not flushed to the disk ({e.GetType().Name})"); }
    }

    // ---- the task's run

    public async Task<int> RunAsync()
    {
        try
        {
            DropOldLog();
            var (installing, run) = Take();
            List<string> arguments = ["--install", installing ? "--unattended" : "--repair"];
            if (run is not null) arguments.AddRange(["--port", run.Port.ToString(CultureInfo.InvariantCulture)]);
            bool stoppedItself = false;
            var log = Limited();
            int? code = await ports.Install(arguments, line =>
            {
                if (line.StartsWith($"[{InstallProblem.TimedOutCode}] ", StringComparison.Ordinal)) stoppedItself = true;
                log(line);
            });
            if (code is null || stoppedItself)
            {
                Say("the installer did not end in time; the next run repairs");
                if (run is { Outcome: null }) Save(run with { Reason = UpdateInstaller.Hung });
                return NotYet;
            }
            Say($"the installer ended with exit code {code}");
            return Finish(run is null ? null : Judge(run, installing, code.Value, IsUpdated()), installing, code.Value);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Say($"COULD NOT RUN: {e.GetType().Name}: {e.Message}");
            return CouldNotRun;
        }
    }

    /// <summary>The request of this version, used once, and whether it is to be installed; else what a cut run left.</summary>
    private (bool Installing, UpdateRequest? Run) Take()
    {
        var request = Read(paths.Request);
        if (request?.Version == paths.Version)
        {
            var age = ports.Time.GetUtcNow() - request.RequestedAt;
            if (age <= MaxAge && age >= -MaxAhead && age <= ports.Uptime())
            {
                Before("take the request");
                File.Move(paths.Request, paths.Running, overwrite: true);
                Say($"installing {paths.Version} over {request.From}");
                return (true, request);
            }
            Say($"the request of {request.RequestedAt:u} to install {paths.Version} is stale or older than the start of Windows: not installed");
            Save(request with { Outcome = Unchanged, Reason = UpdateInstaller.Interrupted });
            Delete(paths.Request);
        }
        else if (request is null && File.Exists(paths.Request))
        {
            Say($"{paths.Request} is not a request: removed");
            Delete(paths.Request);
        }
        return (false, Read(paths.Running));
    }

    /// <summary>What is on the disk decides, not the exit code: 1 also stands for a step that failed after the health check.</summary>
    private static UpdateRequest Judge(UpdateRequest run, bool installing, int code, bool updated) => (run.Outcome, updated, installing) switch
    {
        (not null, _, _) => run,
        (_, true, _) => run with { Outcome = Updated, Reason = null, Warning = code == InstallExit.Done ? null : UpdateInstaller.StepFailed },
        (_, _, false) => run with { Outcome = Repaired, Reason = run.Reason ?? UpdateInstaller.Interrupted },
        _ => run with
        {
            Outcome = code is InstallExit.NoHealthAnswer or InstallExit.FailedAfterSwap ? RolledBack : Unchanged,
            Reason = code == InstallExit.NoHealthAnswer ? UpdateInstaller.Health : UpdateInstaller.InstallerFailed,
        },
    };

    private int Finish(UpdateRequest? run, bool installing, int code)
    {
        // A repair that did not run (another install run holds the lock) proves nothing about the state it saw.
        bool sawNothing = !installing && code == InstallExit.CouldNotRun;
        if (sawNothing || !HasPassed() || ports.Tasks.Read(UpdateInstaller.MainTask) is not { Enabled: true })
        {
            Say("no version that passed the health check runs yet, or another install run is at work; the next run goes on");
            // The reason is kept for the run that ends it; the outcome is that run's. Only "never begun" stays as it is: nothing
            // a later run finds makes that version one that failed.
            bool neverBegan = run is { Outcome: Unchanged, Reason: UpdateInstaller.Interrupted };
            if (run is not null) Save(neverBegan ? run : run with { Outcome = null, Warning = null });
            return NotYet;
        }
        if (run is not null)
        {
            // The verdict is saved before it is handed over: a cut from here on repeats this result, never another.
            Save(run);
            WriteResult(run);
            Delete(paths.Running);
            Say($"{run.Outcome} {run.From} -> {run.Version} {run.Reason} {run.Warning}");
        }
        ports.Tasks.Delete(ports.TemporaryTask);
        return Done;
    }

    private bool HasPassed() => File.Exists(paths.Install.Exe) && !File.Exists(Path.Combine(paths.Install.Bin, InstallPaths.UnverifiedName));

    /// <summary>Whether bin holds the exe of this release and it passed the health check.</summary>
    private bool IsUpdated()
    {
        if (!HasPassed()) return false;
        using FileStream installed = File.OpenRead(paths.Install.Exe), mine = File.OpenRead(paths.Exe);
        return SHA256.HashData(installed).AsSpan().SequenceEqual(SHA256.HashData(mine));
    }

    // ---- the files

    /// <summary>Null when there is none or it is not one; what cannot be read now throws: it says nothing of what the file holds.</summary>
    private static UpdateRequest? Read(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllBytes(path), UpdateJson.Default.UpdateRequest) is
                { Port: >= 1 and <= 65535, Version: { Build: >= 0, Revision: < 0 }, From: null or { Build: >= 0, Revision: < 0 } } request ? request : null;
        }
        catch (JsonException) { return null; }
    }

    private void Save(UpdateRequest run)
    {
        Before("save the run");
        AtomicJsonFile.Write(paths.Running, w => JsonSerializer.Serialize(w, run, UpdateJson.Default.UpdateRequest));
    }

    private void WriteResult(UpdateRequest run)
    {
        Before("write the result");
        AtomicJsonFile.Write(paths.Result, w =>
        {
            w.WriteStartObject();
            w.WriteString("outcome", run.Outcome);
            w.WriteString("from", run.From?.ToString());
            w.WriteString("to", run.Version.ToString());
            w.WriteString("reason", run.Reason);
            w.WriteString("warning", run.Warning);
            w.WriteEndObject();
        });
    }

    private void Delete(string path)
    {
        Before($"delete {Path.GetFileName(path)}");
        File.Delete(path);
    }

    private void Before(string step) => ports.BeforeStep?.Invoke(step);

    // ---- update.log

    private void DropOldLog()
    {
        try { if (new FileInfo(paths.Log) is { Exists: true, Length: > MaxLog } log) log.Delete(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say($"the old log stays ({e.GetType().Name})"); }
    }

    /// <summary>The installer's lines, no more of them than the log may hold.</summary>
    private Action<string> Limited()
    {
        long written = 0;
        return line =>
        {
            if (Interlocked.Add(ref written, line.Length + 30) < MaxLog) Say(line);   // 30: the time before it
        };
    }

    /// <summary>A log that cannot be written never stops a repair.</summary>
    private void Say(string text)
    {
        lock (_gate)
        {
            output.WriteLine($"update-run: {text}");
            try { File.AppendAllText(paths.Log, string.Create(CultureInfo.InvariantCulture, $"{ports.Time.GetLocalNow():yyyy-MM-dd HH:mm:ss zzz} {text}\n")); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { output.WriteLine($"update-run: {paths.Log} was not written ({e.GetType().Name})"); }
        }
    }
}
