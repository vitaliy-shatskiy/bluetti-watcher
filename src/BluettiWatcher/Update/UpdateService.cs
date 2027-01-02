using BluettiWatcher.Decision;

namespace BluettiWatcher.Update;

/// <summary>
/// The program's own update: asks GitHub once a day, tells of a newer signed release once, installs it by a press or by the
/// automatic switch, and turns the installer's result into state, event and problem. One loop does all of it, one thing at a
/// time, beside the poll loop: a request to it only leaves a note and wakes it, and no fault of it reaches the host. The
/// installer outlives this process: it is handed to a temporary task, and the service that runs afterwards reads the result.
/// </summary>
internal sealed class UpdateService : IDisposable
{
    public const string AvailableEvent = "update-available";
    public const string UpdatedEvent = "updated";
    public const string FailedEvent = "update-failed";

    /// <summary>How often the result is looked for while an installer runs.</summary>
    private static readonly TimeSpan ResultEvery = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TaskEvery = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan CleanEvery = TimeSpan.FromHours(1);
    /// <summary>Whether this installation can update itself is asked once a day, sooner while something is in the way.</summary>
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(24);
    private static readonly TimeSpan BlockedEvery = TimeSpan.FromHours(1);

    private enum Phase { Idle, Downloading, Installing, Broker }

    private readonly StationConfig _config;
    private readonly Version _running;
    private readonly bool _enabled;
    private readonly Func<(Reading? Last, DateTimeOffset? At, DateTimeOffset? Outage)> _station;
    private readonly UpdateFeed _feed;
    private readonly UpdateInstaller _installer;
    private readonly BrokerRefresh _broker;
    private readonly Action<string, string> _addEvent;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private readonly long _started;

    private readonly SemaphoreSlim _wake = new(0);
    private readonly Lock _gate = new();
    // all below under the gate
    private Phase _phase;
    private Version? _wanted;                 // the press the loop has not served yet
    private CancellationTokenSource? _automatic;   // the automatic download under way
    private UpdateState? _seen;               // the state as last read or saved
    private PageNote? _problem;               // of the last check, download or preparation; a failed installation is in the state
    private PageNote? _warning;               // updated, a later step failed: until the next start, which a hand-run installer makes
    private PageNote? _blocked;
    private bool _blockKnown;
    private (string Text, long At)? _fault;
    // the loop's own
    private long? _blockAskedAt, _taskAskedAt, _cleanedAt;

    /// <summary>What GET /api/update answers.</summary>
    internal sealed record View(string Current, string? Latest, string State, bool Auto, DateTimeOffset? CheckedAt, Uri? NotesUrl, bool CanInstall, PageNote? Problem, BrokerRefresh.View Broker);

    /// <summary><paramref name="station"/>: the last accepted reading, its time and the next planned outage, as the service has them already.</summary>
    public UpdateService(StationConfig config, Version running, Func<(Reading? Last, DateTimeOffset? At, DateTimeOffset? Outage)> station, UpdateFeed feed,
        UpdateInstaller installer, BrokerRefresh broker, Action<string, string> addEvent, TimeProvider time, Action<string> log)
    {
        (_config, _station, _feed, _installer, _broker, _addEvent, _time, _log) = (config, station, feed, installer, broker, addEvent, time, log);
        _running = ReleaseManifest.Plain(running);
        _enabled = config is { UpdateCheck: true, DryRun: false };
        _started = time.GetTimestamp();
        _blocked = installer.WrongPlace();
    }

    public void Dispose()
    {
        _wake.Dispose();
    }

    /// <summary>A reading came: the rules are judged again.</summary>
    public void AfterPoll()
    {
        if (_enabled) _wake.Release();
    }

    public async Task RunAsync(CancellationToken ct)
    {
        if (!_enabled) return;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await PassAsync(ct);
                bool awaited;
                lock (_gate) awaited = _seen?.Attempt is not null;
                await _wake.WaitAsync(awaited ? ResultEvery : Timeout.InfiniteTimeSpan, ct);
                while (_wake.Wait(0, CancellationToken.None)) { /* several readings during one pass are one pass */ }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e) when (e is not ObjectDisposedException)
            {
                Say($"UPDATE - failed: {e.GetType().Name}: {e.Message}");
                // The next pass comes with the next reading.
                try { await _wake.WaitAsync(ct); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    /// <summary>The same failure is said once an hour: it comes again with every reading and every look of the page.</summary>
    private void Say(string text)
    {
        lock (_gate)
        {
            if (_fault is { } f && string.Equals(f.Text, text, StringComparison.Ordinal) && _time.GetElapsedTime(f.At) < TimeSpan.FromHours(1)) return;
            _fault = (text, _time.GetTimestamp());
        }
        _log(text);
    }

    // ---- what the page asks

    public View Now()
    {
        var broker = _broker.Now();
        lock (_gate)
        {
            var s = Seen() ?? new UpdateState();
            var w = World();
            string current = _running.ToString();
            if (!_enabled) return new View(current, null, "off", s.Auto, s.CheckedAt, null, false, null, broker);
            var offer = UpdatePolicy.Offer(s, w);
            var (acts, why) = UpdatePolicy.Button(s, w);
            var (state, problem) = StateOf(s, offer, why);
            acts &= _phase == Phase.Idle;
            if (_phase == Phase.Broker && offer is not null) problem ??= Busy();
            // A step that failed after the update sends the user to this version's own release.
            var notes = offer?.Version ?? (_warning is null ? null : _running);
            return new View(current, offer?.Version.ToString(), state, s.Auto, s.CheckedAt, notes is null ? null : UpdateFeed.NotesAddress(notes), acts, problem, broker);
        }
    }

    private (string State, PageNote? Problem) StateOf(UpdateState s, OfferedRelease? offer, PageNote? why)
    {
        if (_phase == Phase.Downloading) return ("downloading", null);
        if (_phase == Phase.Installing || s.Attempt is not null) return ("installing", null);
        if (offer is not null && _blocked is not null) return ("blocked", _blocked);
        // What holds now comes before what went wrong earlier: "try again" helps nobody without the mains.
        if (why?.Code is UpdateCodes.NeedsMains) return ("available", why);
        if (_problem is not null) return ("failed", _problem);
        if (offer is null) return ("current", _warning);
        if (s.Failed is { } f && f.Version == offer.Version) return ("failed", Failure(f.Reason, f.Version));
        return ("available", why);
    }

    private static PageNote Failure(string reason, Version version) => new(reason, reason switch
    {
        UpdateInstaller.Health => $"{version} did not answer its health check: the previous version runs again",
        UpdateInstaller.Hung => $"the installation of {version} took too long and was ended",
        UpdateInstaller.Interrupted => $"the installation of {version} was cut half-way: the previous version runs",
        _ => $"{version} was not installed: the previous version runs",
    }, version.ToString());

    private static PageNote Disk() => new(UpdateCodes.Disk, $"{UpdateStateFile.FileName} cannot be read or written");

    private static PageNote Busy() => new(UpdateCodes.Busy, "an update is already under way");

    private static PageNote Off() => new(UpdateCodes.Off, "updates are off: updateCheck is false, or this is a dry run");

    /// <summary>The automatic switch; null = saved. Turned off, it ends an automatic download that is under way.</summary>
    public PageNote? SetAuto(bool on)
    {
        lock (_gate)
        {
            if (Change(s => s with { Auto = on }) is null) return Disk();
            if (!on) _automatic?.Cancel();
        }
        _wake.Release();
        return null;
    }

    /// <summary>The button; null = the installation was taken on. A refused press is not remembered.</summary>
    public PageNote? PressInstall()
    {
        lock (_gate)
        {
            if (!_enabled) return Off();
            if (_phase != Phase.Idle) return Busy();
            if (Seen() is not { } s) return Disk();
            var w = World();
            var (acts, problem) = UpdatePolicy.Button(s, w);
            if (!acts) return problem ?? new PageNote(UpdateCodes.NoOffer, "there is no newer release to install");
            (_phase, _wanted, _problem) = (Phase.Downloading, UpdatePolicy.Offer(s, w)!.Version, null);
        }
        _wake.Release();
        return null;
    }

    /// <summary>The admin broker's button; null = taken on.</summary>
    public PageNote? PressBroker()
    {
        lock (_gate)
        {
            if (!_enabled) return Off();
            // The elevated step reads the installed service's data directory, not this one's.
            if (_installer.WrongPlace() is { } place) return place;
            if (_phase != Phase.Idle || Seen()?.Attempt is not null) return Busy();
            if (_broker.Press() is { } refused) return refused;
            _phase = Phase.Broker;
        }
        _wake.Release();
        return null;
    }

    // ---- the state

    private UpdateWorld World(bool justAsked = false)
    {
        var (last, at, outage) = _station();
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            return new UpdateWorld
            {
                Now = now,
                Uptime = _time.GetElapsedTime(_started),
                Running = _running,
                Enabled = _enabled,
                Mains = last is null ? Grid.Unknown : StationDecision.GridOf(last),
                ReadingAge = now - at,
                MaxGap = TimeSpan.FromSeconds(_config.MaxGapSec),
                SourcesOff = _config.SourcesOff,
                OutageStart = outage,
                Blocked = _blocked,
                JustAsked = justAsked,
            };
        }
    }

    private UpdateState? Seen() => _seen ??= UpdateStateFile.Load(_config.DataDir, Say);

    /// <summary>
    /// Reads the state, saves what <paramref name="change"/> makes of it and returns that; null when it could not be read or
    /// saved, or the change gave null: what the state was to record must not be done then.
    /// </summary>
    private UpdateState? Change(Func<UpdateState, UpdateState?> change)
    {
        lock (_gate)
        {
            if (UpdateStateFile.Load(_config.DataDir, Say) is not { } s) return null;
            _seen = s;
            if (change(s) is not { } next) return null;
            if (next != s && !UpdateStateFile.TrySave(_config.DataDir, next, Say)) return null;
            return _seen = next;
        }
    }

    // ---- the loop

    /// <summary>One pass: a press, else the result of a run, else the daily check, the notice and the automatic installation.</summary>
    internal async Task PassAsync(CancellationToken ct)
    {
        if (!_enabled || await PressedAsync(ct)) return;
        lock (_gate) if (_problem?.Code is UpdateCodes.Busy or UpdateCodes.NeedsMains) _problem = null;   // told of the moment of a press
        if (Change(s => UpdatePolicy.Sane(s, World())) is not { } state) return;
        if (state.Attempt is { } attempt)
        {
            await AwaitResultAsync(state, attempt, ct);
            return;
        }
        _installer.RemoveResult();   // of a run nobody waits for
        FeedAnswer.Found? found = null;
        if (UpdatePolicy.CheckDue(state, World())) found = await AskAsync(UpdateStep.None, ct) as FeedAnswer.Found;
        await CheckBlockAsync(ct);
        Tell();
        await InstallByItselfAsync(found, ct);
        await CleanAsync(ct);
    }

    /// <summary>One request, saved before it goes out; null when the state could not be saved.</summary>
    private async Task<FeedAnswer?> AskAsync(UpdateStep step, CancellationToken ct)
    {
        if (Change(s => UpdatePolicy.Asked(s, _time.GetUtcNow(), step)) is null) return null;
        var answer = await _feed.CheckAsync(ct);
        if (Change(s => UpdatePolicy.Answered(s, answer, _time.GetUtcNow())) is null) return null;
        lock (_gate)
        {
            _problem = answer switch
            {
                FeedAnswer.NoAnswer => _problem,
                FeedAnswer.Refused { Problem: var p } => p,
                FeedAnswer.Found or FeedAnswer.NoRelease => null,
            };
        }
        _log("UPDATE - " + answer switch
        {
            FeedAnswer.Found { Manifest: var m } => $"the latest release is {m.Version}, signed {m.SignedAt:yyyy-MM-dd HH:mm} UTC",
            FeedAnswer.NoRelease => "no signed release",
            FeedAnswer.Refused { Problem.Text: var text } => $"the latest release is refused: {text}",
            FeedAnswer.NoAnswer { Detail: var detail } => $"GitHub gave no answer ({detail}): asked again tomorrow",
        });
        return answer;
    }

    private bool Due(ref long? last, TimeSpan every)
    {
        if (last is { } at && _time.GetElapsedTime(at) < every) return false;
        last = _time.GetTimestamp();
        return true;
    }

    /// <summary>Whether this installation can update itself matters, and is asked, only with a release to install.</summary>
    private async Task CheckBlockAsync(CancellationToken ct)
    {
        bool fine;
        lock (_gate)
        {
            if (Seen() is not { } s || UpdatePolicy.Offer(s, World()) is null) return;
            fine = _blockKnown && _blocked is null;
        }
        if (!Due(ref _blockAskedAt, fine ? CheckEvery : BlockedEvery)) return;
        var (known, problem) = await _installer.CheckAsync(ct);
        lock (_gate) (_blockKnown, _blocked) = (known, problem);
        if (problem is not null) _log($"UPDATE - cannot be installed from here: {problem.Text}");
    }

    private void Tell()
    {
        var w = World();
        Version? told = null;
        Change(s =>
        {
            if (UpdatePolicy.Offer(s, w) is not { Version: var v } || v == s.Told) return null;
            told = v;
            return s with { Told = v };
        });
        if (told is null) return;
        lock (_gate) if (_seen?.Told != told) return;   // not saved: it would be told at every pass
        _addEvent(AvailableEvent, $"Bluetti Watcher {told} is out: the button to install it is on the page, in Settings");
    }

    // ---- an installation

    /// <summary>Serves a press the page left; false = none.</summary>
    private async Task<bool> PressedAsync(CancellationToken ct)
    {
        Version? wanted;
        lock (_gate)
        {
            if (_phase == Phase.Idle) return false;
            wanted = _wanted;
        }
        try
        {
            if (wanted is null)
            {
                await _broker.RunAsync(RunningZipAsync, ct);
                // The zip it refused is fetched anew by the next press.
                if (_broker.Now().Problem?.Code is BrokerRefresh.Refused && await _installer.TaskStateAsync(ct) == UpdateTaskState.None)
                    _installer.Remove([UpdatePackage.FolderOf(_installer.Folder, _running)]);
                return true;
            }
            PageNote? problem = Failure(UpdateInstaller.InstallerFailed, wanted);   // stays when the installation breaks on a defect
            try { problem = await InstallPressedAsync(wanted, ct); }
            finally { Fail(problem); }
        }
        finally
        {
            lock (_gate) (_phase, _wanted) = (Phase.Idle, null);
        }
        return true;
    }

    private void Fail(PageNote? problem)
    {
        lock (_gate) _problem = problem;
    }

    private async Task<PageNote?> InstallPressedAsync(Version wanted, CancellationToken ct)
    {
        await CheckBlockAsync(ct);
        lock (_gate) if (_blocked is not null) return null;   // the state says it
        if (await AskAsync(UpdateStep.None, ct) is not { } answer) return Disk();
        if (UpdatePolicy.Unconfirmed(wanted, answer) is { } problem) return problem;
        return await InstallAsync((FeedAnswer.Found)answer, automatic: false, ct, ct);
    }

    private UpdateStep Step(bool justAsked)
    {
        var w = World(justAsked);
        lock (_gate) return Seen() is { } s ? UpdatePolicy.Automatic(s, w) : UpdateStep.None;
    }

    private async Task InstallByItselfAsync(FeedAnswer.Found? found, CancellationToken ct)
    {
        var step = Step(found is not null);
        if (step == UpdateStep.Ask)
        {
            found = await AskAsync(UpdateStep.Ask, ct) as FeedAnswer.Found;
            step = found is null ? UpdateStep.None : Step(justAsked: true);
        }
        if (step != UpdateStep.Install || found is null) return;
        using var off = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_gate)
        {
            if (_phase != Phase.Idle) return;   // a press came first
            (_phase, _problem, _automatic) = (Phase.Downloading, null, off);
        }
        try { Fail(await InstallAsync(found, automatic: true, off.Token, ct)); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { _log($"UPDATE - {found.Manifest.Version}: the automatic update was turned off, the download is not used"); }
        finally
        {
            lock (_gate) (_phase, _automatic) = (Phase.Idle, null);
        }
    }

    /// <summary>
    /// Downloads, verifies and unpacks the release, then hands it to the temporary task. Null when it was handed over, or when
    /// nobody waits to hear why not. <paramref name="download"/> ends the preparation, <paramref name="stop"/> the service.
    /// </summary>
    private async Task<PageNote?> InstallAsync(FeedAnswer.Found release, bool automatic, CancellationToken download, CancellationToken stop)
    {
        var version = release.Manifest.Version;
        if (await TaskInTheWayAsync(version, pressed: !automatic, download) is { } busy) return busy;
        _log($"UPDATE - downloading {version}{(automatic ? " (automatic)" : "")}");
        var problem = await UpdatePackage.DownloadAsync(_feed, release, _installer.Folder, download)
            ?? await UpdatePackage.UnpackAsync(UpdatePackage.ZipOf(_installer.Folder, release.Manifest), release.Manifest, _installer.PackageOf(version), download);
        if (problem is not null)
        {
            _log($"UPDATE - {version} is not installed: {problem.Text}");
            return problem;
        }
        // The download took its time: the mains, the outage and the switch are looked at again.
        if (automatic)
        {
            if (Step(justAsked: true) != UpdateStep.Install) return null;
        }
        else
        {
            var w = World();
            lock (_gate)
            {
                if (Seen() is not { } s) return Disk();
                if (UpdatePolicy.Button(s, w) is (false, var why)) return why;
            }
        }
        return await HandOverAsync(release.Manifest, automatic, stop);
    }

    /// <summary>A press replaces a task that nobody waits for and that does not run: one that cannot run would be in the way for good.</summary>
    private async Task<PageNote?> TaskInTheWayAsync(Version version, bool pressed, CancellationToken ct) => await _installer.TaskStateAsync(ct) switch
    {
        UpdateTaskState.None => null,
        UpdateTaskState.Idle when pressed => null,
        UpdateTaskState.Unknown => Failure(UpdateInstaller.InstallerFailed, version),
        _ => Busy(),
    };

    private async Task<PageNote?> HandOverAsync(ReleaseManifest release, bool automatic, CancellationToken stop)
    {
        var version = release.Version;
        try { _installer.WriteRequest(_running, version, automatic, _time.GetUtcNow()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Disk(); }
        var w = World();
        lock (_gate)
        {
            if (Change(s => automatic && !s.Auto ? null : UpdatePolicy.Started(s, w, version, automatic)) is null)
            {
                _installer.TakeBackRequest();
                return automatic ? null : Disk();
            }
            _phase = Phase.Installing;
            _warning = null;
        }
        bool? started = await _installer.StartAsync(release, stop);
        if (started == false) Ended(new UpdateInstaller.Result(version, UpdateInstaller.InstallerFailed), version);
        else if (started == true) _log($"UPDATE - {version} was handed to its installer");
        return null;
    }

    // ---- the return

    private async Task AwaitResultAsync(UpdateState state, UpdateAttempt attempt, CancellationToken ct)
    {
        var result = _installer.ReadResult();
        if (result is null)
        {
            if (!UpdatePolicy.AttemptLost(state, World(), taskExists: false) || !Due(ref _taskAskedAt, TaskEvery)) return;
            var task = await _installer.TaskStateAsync(ct);
            if (task == UpdateTaskState.Unknown || !UpdatePolicy.AttemptLost(state, World(), taskExists: task != UpdateTaskState.None)) return;
            // The task leaves its result before it goes, so it is looked for once more.
            bool begun = !_installer.TakeBackRequest();
            result = _installer.ReadResult() ?? new UpdateInstaller.Result(attempt.To, _running == attempt.To ? null : UpdateInstaller.Interrupted, Begun: begun);
        }
        if (result.To != attempt.To)
        {
            _log($"UPDATE - result.json tells of {result.To}, not of {attempt.To}: removed");
            _installer.RemoveResult();
            return;
        }
        if (Ended(result, attempt.To)) _installer.RemoveResult();
    }

    /// <summary>False when the state could not be saved: the result stays for the next pass.</summary>
    private bool Ended(UpdateInstaller.Result result, Version to)
    {
        if (Change(s => result.Begun ? UpdatePolicy.Ended(s, result.Failure) : s with { Attempt = null }) is null) return false;
        lock (_gate)
        {
            _problem = null;
            _warning = result is { Failure: null, Warning: true }
                ? new PageNote(UpdateInstaller.StepFailed, $"{to} runs, but a later step of its installer failed: see update.log", to.ToString())
                : null;
        }
        string text = result.Failure is { } reason
            ? result.Begun ? $"the update failed: {Failure(reason, to).Text}" : $"the installation of {to} was cut before it began: nothing was changed, it is offered again"
            : $"Bluetti Watcher {to} is installed{(result.Warning ? ", but a later step of its installer failed: see update.log" : "")}";
        _log($"UPDATE - {text}");
        _addEvent(result.Failure is null ? UpdatedEvent : FailedEvent, text);
        return true;
    }

    // ---- the folders

    /// <summary>The signed zip of the running version for the broker: the one the update left, else downloaded (a hand-run installation leaves none).</summary>
    private async Task<PageNote?> RunningZipAsync(CancellationToken ct)
    {
        // The elevated command takes the highest version it finds: a failed update's folder must not be that one.
        var others = _installer.Leftovers(_running, brokerDone: false);
        bool there = _installer.HasZip(_running);
        if (there && others.Count == 0) return null;
        if (await TaskInTheWayAsync(_running, pressed: false, ct) is { } busy) return busy;
        _installer.Remove(others);
        if (there) return null;
        return await AskAsync(UpdateStep.None, ct) switch
        {
            null => Disk(),
            FeedAnswer.Found { Manifest.Version: var v } found when v == _running => await UpdatePackage.DownloadAsync(_feed, found, _installer.Folder, ct),
            FeedAnswer.NoAnswer => UpdatePackage.DownloadFailed("GitHub did not answer"),
            FeedAnswer.Refused { Problem: var p } => p,
            _ => new PageNote(BrokerRefresh.Failed, $"{_running} is not the latest release, only that one can be downloaded: update the service first"),
        };
    }

    private async Task CleanAsync(CancellationToken ct)
    {
        bool brokerDone = _broker.Now().State is BrokerRefresh.Current or BrokerRefresh.None;
        if (_installer.Leftovers(_running, brokerDone).Count == 0 || !Due(ref _cleanedAt, CleanEvery)) return;
        if (await _installer.TaskStateAsync(ct) == UpdateTaskState.None) _installer.Remove(_installer.Leftovers(_running, brokerDone));
    }
}
