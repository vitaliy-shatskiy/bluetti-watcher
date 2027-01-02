using System.ComponentModel;
using System.Net;
using System.Text.Json;
using BluettiWatcher.Decision;
using BluettiWatcher.Install.Windows;
using BluettiWatcher.Io;
using BluettiWatcher.Tests.Install;
using BluettiWatcher.Update;
using static BluettiWatcher.Tests.Update.Ux;

namespace BluettiWatcher.Tests.Update;

/// <summary>An installed service in a temp folder: GitHub, the scheduler, the release, the clock and the elevation are the test's.</summary>
internal sealed class UpdateDesk : IDisposable
{
    public static readonly byte[] Release = Zip(("install.ps1", "exit 0"), ("tools/update-run.ps1", "exit 0"), ("bin/BluettiWatcher.exe", "MZ"));

    private readonly FakeGitHub _gitHub;
    private readonly List<IDisposable> _made = [];

    public UpdateDesk()
    {
        Config = new StationConfig { DataDir = Path.Combine(Path.GetTempPath(), "bluetti-watcher-upd-" + Guid.NewGuid().ToString("N")) };
        Directory.CreateDirectory(Config.DataDir);
        Installer = new FakeRelease(this);
        _gitHub = new FakeGitHub(uri => uri.AbsolutePath.EndsWith(".json", StringComparison.Ordinal) ? Latest() : ZipAnswer());
    }

    public StationConfig Config { get; }
    public SteppingClock Clock { get; } = new(Noon);
    public FakeRelease Installer { get; }
    /// <summary>The access list of the logon task; null = there is no such task.</summary>
    public string? MainAccess { get; set; } = TestTask.Sddl;
    /// <summary>The temporary task; null = there is none.</summary>
    public ScheduledTaskState? UpdateTask { get; set; }
    /// <summary>What asking the scheduler throws.</summary>
    public Exception? NoTasks { get; set; }
    /// <summary>Called whenever the service looks at the station.</summary>
    public Action? Looked { get; set; }
    public List<(string Kind, string Text)> Events { get; } = [];
    public List<string> Log { get; } = [];
    public Func<HttpResponseMessage> Latest { get; set; } = () => Bytes(UpdateJson(TextFor(Release)));
    public Func<HttpResponseMessage> ZipAnswer { get; set; } = () => Bytes(Release);
    public int Requests => _gitHub.Seen.Count;
    public Reading? Reading { get; set; } = Fx.Grid(80);
    public Version? Broker { get; set; }
    public Func<string, Task<int>> Elevate { get; set; } = _ => throw new InvalidOperationException("no prompt expected");
    public string? ProcessFolder { get; set; }
    /// <summary>What looking at the station throws.</summary>
    public Exception? Fault { get; set; }
    public Action<string>? Said { get; set; }

    public static void Put(string path, string text) => File.WriteAllText(path, text);
    public static string Text(string path) => File.ReadAllText(path);

    private ScheduledTaskInfo? ReadTask(string name)
    {
        if (NoTasks is not null) throw NoTasks;
        if (string.Equals(name, "BluettiWatcherUpdate", StringComparison.Ordinal)) return UpdateTask is { } state ? new ScheduledTaskInfo("", "", state, true) : null;
        Assert.Equal("BluettiWatcher", name);
        return MainAccess is { } access ? new ScheduledTaskInfo("", access, ScheduledTaskState.Running, true) : null;
    }

    private (Reading?, DateTimeOffset?, DateTimeOffset?) Station()
    {
        Looked?.Invoke();
        return Fault is null ? (Reading, Clock.GetUtcNow(), null) : throw Fault;
    }

    private void Say(string text)
    {
        Log.Add(text);
        Said?.Invoke(text);
    }

    public string InUpdate(params string[] path) => Path.Combine([Config.DataDir, "update", .. path]);
    public UpdateState State => UpdateStateFile.Load(Config.DataDir, Log.Add)!;
    public void Save(UpdateState state) => Assert.True(UpdateStateFile.TrySave(Config.DataDir, state, Log.Add));

    /// <summary>A service as a start makes it; the files and the clock are the ones before.</summary>
    public UpdateService Start(string running = "2.2.0")
    {
        var version = new Version(running + ".0");   // as an assembly has it
        var feed = new UpdateFeed(Clock, Keys, _gitHub);
        var service = new UpdateService(Config, version, Station, feed,
            new UpdateInstaller(Config, Installer, Log.Add, Config.DataDir, ProcessFolder ?? Path.Combine(Config.DataDir, "bin"), new ReadOnlyTasks(ReadTask)),
            new BrokerRefresh(version, () => Broker, (exe, _) => Elevate(exe), Clock, Log.Add),
            (kind, text) => Events.Add((kind, text)), Clock, Say);
        _made.Add(service);
        _made.Add(feed);
        return service;
    }

    /// <summary>A service that runs for ten minutes and has asked GitHub.</summary>
    public async Task<UpdateService> Offering()
    {
        var service = Start();
        Clock.Advance(TimeSpan.FromMinutes(10));
        await service.PassAsync(CancellationToken.None);
        return service;
    }

    /// <summary>What the update run leaves.</summary>
    public void Result(string outcome, string? reason = null, string? warning = null, string to = "2.2.1") => File.WriteAllText(InUpdate("result.json"),
        $$"""{ "outcome": "{{outcome}}", "from": "2.2.0", "to": "{{to}}", "reason": {{Quoted(reason)}}, "warning": {{Quoted(warning)}} }""");

    private static string Quoted(string? s) => s is null ? "null" : $"\"{s}\"";

    public void Dispose()
    {
        foreach (var d in _made) d.Dispose();
        _gitHub.Dispose();
        Directory.Delete(Config.DataDir, recursive: true);
    }
}

/// <summary>The unpacked release's exe as the service starts it: <c>--update-register</c>.</summary>
internal sealed class FakeRelease(UpdateDesk desk) : IProcessRunner
{
    public int RegisterExit { get; set; }
    /// <summary>The task is quick: it has the request before the command ends.</summary>
    public bool TakesRequest { get; set; } = true;
    public List<string> Started { get; } = [];
    public JsonElement Request { get; private set; }
    public UpdateAttempt? SavedAttempt { get; private set; }

    public Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct, IReadOnlyDictionary<string, string>? env = null)
    {
        Assert.Equal(["--update-register"], args);
        // What was checked is what runs: nobody puts another file in its place now.
        Assert.Throws<IOException>(() => File.WriteAllText(exe, "other"));
        Assert.Throws<IOException>(() => File.Delete(exe));
        Assert.Equal("MZ", UpdateDesk.Text(exe));
        Started.Add(exe);
        Request = JsonElement.Parse(UpdateDesk.Text(desk.InUpdate("request.json")));
        SavedAttempt = desk.State.Attempt;
        if (TakesRequest) File.Move(desk.InUpdate("request.json"), desk.InUpdate("running.json"), overwrite: true);
        return Task.FromResult(new ProcessResult(RegisterExit, ["update-run"], false));
    }
}

/// <summary>The scheduler as the service uses it: it only reads.</summary>
internal sealed class ReadOnlyTasks(Func<string, ScheduledTaskInfo?> read) : IScheduledTasks
{
    public ScheduledTaskInfo? Read(string name) => read(name);
    public void Register(string name, string xml, string sddl) => throw Changed();
    public void SetSecurity(string name, string sddl) => throw Changed();
    public void SetEnabled(string name, bool enabled) => throw Changed();
    public void SetTriggerTime(string name, DateTimeOffset at) => throw Changed();
    public void Start(string name) => throw Changed();
    public void Stop(string name) => throw Changed();
    public bool Delete(string name) => throw Changed();

    private static NotSupportedException Changed() => new("the service changes no task");
}

public sealed class UpdateServiceTests : IDisposable
{
    /// <summary>How long a test waits for the loop's own thread before it fails.</summary>
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    /// <summary>What a task registered from an elevated shell gives the user.</summary>
    private const string ReadOnly = "D:(A;;FA;;;SY)(A;;FR;;;WD)";

    private readonly UpdateDesk _desk = new();

    public void Dispose() => _desk.Dispose();

    private static Task Pass(UpdateService s) => s.PassAsync(CancellationToken.None);

    private static (string State, string? Problem, bool CanInstall) Seen(UpdateService s) => (s.Now().State, s.Now().Problem?.Code, s.Now().CanInstall);

    [Fact]
    public async Task Check_NewerRelease_IsOfferedAndToldOnce()
    {
        var service = _desk.Start();
        await Pass(service);
        Assert.Equal(0, _desk.Requests);   // the first minutes after a start
        Assert.Equal(("current", null, false), Seen(service));

        _desk.Clock.Advance(TimeSpan.FromMinutes(5));
        await Pass(service);
        await Pass(service);
        Assert.Equal(1, _desk.Requests);
        var view = service.Now();
        Assert.Equal(("2.2.0", "2.2.1", "available", true, null), (view.Current, view.Latest, view.State, view.CanInstall, view.Problem));
        Assert.Equal("https://github.com/vitaliy-shatskiy/bluetti-watcher/releases/tag/v2.2.1", view.NotesUrl!.AbsoluteUri);

        // the next day, and after a restart: asked again, told no more
        _desk.Clock.Advance(TimeSpan.FromHours(24));
        await Pass(service);
        await Pass(_desk.Start());
        Assert.Equal(2, _desk.Requests);
        var (kind, text) = Assert.Single(_desk.Events);
        Assert.Equal("update-available", kind);
        Assert.Contains("2.2.1", text, StringComparison.Ordinal);
        Assert.Empty(_desk.Installer.Started);   // the switch is off
    }

    [Fact]
    public async Task Check_StateThatCannotBeRead_AsksNothing()
    {
        Directory.CreateDirectory(UpdateStateFile.PathOf(_desk.Config.DataDir));
        var service = await _desk.Offering();
        Assert.Equal(0, _desk.Requests);
        Assert.Equal("disk", service.SetAuto(true)?.Code);
        Assert.Single(_desk.Log, l => l.Contains("cannot be read", StringComparison.Ordinal));   // not once for every look
    }

    [Fact]
    public async Task Check_UntrustedRelease_SaysWhyUntilAGoodOneComes()
    {
        _desk.Latest = () => Bytes(UpdateJson(TextFor(UpdateDesk.Release, "2.3.0"), over: "{}"));
        var service = await _desk.Offering();
        Assert.Equal(("failed", "bad-signature", false), Seen(service));
        _desk.Latest = () => new HttpResponseMessage(HttpStatusCode.NotFound);
        _desk.Clock.Advance(TimeSpan.FromHours(24));
        await Pass(service);
        Assert.Equal(("current", null, false), Seen(service));
    }

    // The whole way with a signed release: the press, the hand-over, and the start that finds what the installer left.
    [Theory]
    [InlineData("updated", null, null, "2.2.1", "current", null, false, "updated")]
    [InlineData("updated", null, "step-failed", "2.2.1", "current", "step-failed", false, "updated")]
    [InlineData("rolled-back", "health", null, "2.2.0", "failed", "health", true, "update-failed")]
    [InlineData("unchanged", "installer-failed", null, "2.2.0", "failed", "installer-failed", true, "update-failed")]
    [InlineData("unchanged", "interrupted", null, "2.2.0", "available", null, true, "update-failed")]   // cut before it began
    [InlineData("repaired", "interrupted", null, "2.2.0", "failed", "interrupted", true, "update-failed")]
    [InlineData("repaired", "hung", null, "2.2.0", "failed", "hung", true, "update-failed")]
    public async Task Install_Pressed_HandsTheVerifiedReleaseToTheTask(string outcome, string? reason, string? warning, string runs, string state, string? problem, bool canInstall, string told)
    {
        _desk.Config.Port = 18977;
        var service = await _desk.Offering();
        Assert.Null(service.PressInstall());
        Assert.Equal(("downloading", null, false), Seen(service));
        Assert.Equal("busy", service.PressInstall()?.Code);
        await Pass(service);
        Assert.Equal(("installing", null, false), Seen(service));
        Assert.Equal("busy", service.PressInstall()?.Code);

        Assert.Equal(_desk.InUpdate("2.2.1", "pkg", "bin", "BluettiWatcher.exe"), Assert.Single(_desk.Installer.Started));
        var request = _desk.Installer.Request;
        Assert.Equal(("2.2.1", "2.2.0", 18977, false),
            (request.GetProperty("version").GetString(), request.GetProperty("from").GetString(), request.GetProperty("port").GetInt32(), request.GetProperty("auto").GetBoolean()));
        Assert.Equal(_desk.Clock.GetUtcNow(), request.GetProperty("requestedAt").GetDateTimeOffset());
        Assert.EndsWith("Z", request.GetProperty("requestedAt").GetString(), StringComparison.Ordinal);
        Assert.Equal((V220, V221), (_desk.Installer.SavedAttempt?.From, _desk.Installer.SavedAttempt?.To));   // saved before the installer started

        var next = _desk.Start(runs);
        await Pass(next);
        Assert.Equal("installing", next.Now().State);   // it answers its health check, the installer has more to do
        _desk.Events.Clear();
        _desk.Result(outcome, reason, warning);
        await Pass(next);
        Assert.Equal((state, problem, canInstall), Seen(next));
        if (problem is not null) Assert.Equal(["2.2.1"], next.Now().Problem!.Args);
        Assert.False(File.Exists(_desk.InUpdate("result.json")));

        _desk.Result(outcome, reason, warning);   // a badly timed cut: the same result once more
        await Pass(next);
        Assert.Equal((state, problem, canInstall), Seen(next));
        Assert.Equal(told, Assert.Single(_desk.Events).Kind);
        Assert.False(File.Exists(_desk.InUpdate("result.json")));
    }

    [Fact]
    public async Task Install_MainsOff_IsRefusedAndNotRemembered()
    {
        var service = await _desk.Offering();
        _desk.Reading = Fx.Bat(60);
        Assert.Equal(("available", "needs-mains", false), Seen(service));
        Assert.Equal("needs-mains", service.PressInstall()?.Code);
        _desk.Reading = Fx.Grid(60);
        await Pass(service);
        Assert.Empty(_desk.Installer.Started);
        Assert.Equal(("available", null, true), Seen(service));

        // the mains goes while the zip comes
        _desk.ZipAnswer = () =>
        {
            _desk.Reading = Fx.Bat(60);
            return Bytes(UpdateDesk.Release);
        };
        Assert.Null(service.PressInstall());
        await Pass(service);
        Assert.Empty(_desk.Installer.Started);
        Assert.Null(_desk.State.Attempt);
        Assert.Equal(("available", "needs-mains", false), Seen(service));
        _desk.Reading = Fx.Grid(60);
        await Pass(service);
        Assert.Equal(("available", null, true), Seen(service));
    }

    [Fact]
    public void Install_FailedBeforeAndMainsOffNow_NamesTheMains()
    {
        _desk.Save(Offered() with { Auto = false, Failed = new UpdateFailure(V221, "health") });
        var service = _desk.Start();
        Assert.Equal(("failed", "health", true), Seen(service));
        _desk.Reading = Fx.Bat(60);
        Assert.Equal(("available", "needs-mains", false), Seen(service));
    }

    // A zip the broker refuses is fetched anew by the next press
    [Fact]
    public async Task Broker_ZipRefused_IsFetchedAnew()
    {
        var service = _desk.Start("2.2.1");
        _desk.Broker = V220;
        var seen = new List<bool>();
        _desk.Elevate = _ =>
        {
            seen.Add(File.Exists(_desk.InUpdate("2.2.1", "update.json")));
            return Task.FromResult(1);
        };
        Assert.Null(service.PressBroker());
        await Pass(service);
        Assert.Equal("broker-refused", service.Now().Broker.Problem?.Code);
        Assert.False(Directory.Exists(_desk.InUpdate("2.2.1")));
        int asked = _desk.Requests;
        Assert.Null(service.PressBroker());
        await Pass(service);
        Assert.Equal((2, asked + 2), (seen.Count(there => there), _desk.Requests));   // update.json and the zip once more
    }

    [Theory]
    [InlineData("withdrawn", "withdrawn", "failed")]
    [InlineData("other signature", "bad-signature", "failed")]
    [InlineData("other zip", "bad-file", "failed")]
    [InlineData("no answer", "download-failed", "failed")]
    [InlineData("old task", "busy", "failed")]
    public async Task Install_PreparationFails_HandsOverNothingAndSaysWhy(string what, string problem, string state)
    {
        var service = await _desk.Offering();
        switch (what)
        {
            case "withdrawn": _desk.Latest = () => new HttpResponseMessage(HttpStatusCode.NotFound); break;
            case "other signature": _desk.Latest = () => Bytes(UpdateJson(TextFor(UpdateDesk.Release), over: "{}")); break;
            case "other zip": _desk.ZipAnswer = () => Bytes([.. UpdateDesk.Release, 0]); break;
            case "no answer": _desk.Latest = () => throw new HttpRequestException("no such host"); break;
            default: _desk.UpdateTask = ScheduledTaskState.Running; break;
        }
        Assert.Null(service.PressInstall());
        await Pass(service);
        Assert.Equal((state, problem), (service.Now().State, service.Now().Problem?.Code));
        Assert.Empty(_desk.Installer.Started);
        Assert.Equal((null, null), (_desk.State.Attempt, _desk.State.Failed));   // not an attempt, marks no version failed
        Assert.False(Directory.Exists(_desk.InUpdate("2.2.1")));
        if (!string.Equals(problem, "busy", StringComparison.Ordinal)) return;
        await Pass(service);   // it told of a moment, not of the release
        Assert.Equal(("available", null, true), Seen(service));
    }

    [Fact]
    public async Task Install_TaskThatCannotRun_IsOverAfterAnHourAndAPressReplacesIt()
    {
        var service = await _desk.Offering();
        Assert.Null(service.PressInstall());
        await Pass(service);
        _desk.UpdateTask = ScheduledTaskState.Ready;
        _desk.Clock.Advance(TimeSpan.FromMinutes(55));
        await Pass(service);
        Assert.Equal("installing", service.Now().State);
        _desk.Clock.Advance(TimeSpan.FromMinutes(5));
        await Pass(service);
        Assert.Equal(("failed", "interrupted", true), Seen(service));
        Assert.Equal("update-failed", _desk.Events[^1].Kind);

        Assert.Null(service.PressInstall());
        await Pass(service);
        Assert.Equal(("installing", 2), (service.Now().State, _desk.Installer.Started.Count));
    }

    [Fact]
    public async Task Install_RegistrationRefused_IsAFailureAndTheRequestIsTakenBack()
    {
        var service = await _desk.Offering();
        (_desk.Installer.RegisterExit, _desk.Installer.TakesRequest) = (1, false);
        Assert.Null(service.PressInstall());
        await Pass(service);
        Assert.Equal(("failed", "installer-failed", true), Seen(service));
        Assert.Equal(["update-available", "update-failed"], _desk.Events.Select(e => e.Kind));
        Assert.Empty(Directory.GetFiles(_desk.InUpdate()));

        // no clear answer, and the task has the request: it runs until it says otherwise
        (_desk.Installer.RegisterExit, _desk.Installer.TakesRequest) = (2, true);
        Assert.Null(service.PressInstall());
        await Pass(service);
        Assert.Equal("installing", service.Now().State);
    }

    // between the check of the download and the start something wrote into the unpacked release
    [Theory]
    [InlineData("the exe", "bin/BluettiWatcher.exe of the unpacked release is not the signed one")]
    [InlineData("a library beside it", "bin/version.dll of the unpacked release is not the signed one")]
    [InlineData("a file gone", "the unpacked release has no install.ps1")]
    [InlineData("no exe", "")]
    [InlineData("the zip", "the zip's hash is not the signed one")]
    public async Task Install_UnpackedReleaseChanged_StartsNothing(string what, string why)
    {
        var service = await _desk.Offering();
        string pkg = _desk.InUpdate("2.2.1", "pkg"), exe = Path.Combine(pkg, "bin", "BluettiWatcher.exe");
        _desk.Looked = () =>
        {
            if (!File.Exists(exe)) return;
            switch (what)
            {
                case "the exe": UpdateDesk.Put(exe, "ZM"); break;
                case "a library beside it": UpdateDesk.Put(Path.Combine(pkg, "bin", "version.dll"), "MZ"); break;
                case "a file gone": File.Delete(Path.Combine(pkg, "install.ps1")); break;
                case "no exe": File.Delete(exe); break;
                default: File.WriteAllBytes(_desk.InUpdate("2.2.1", "bw.zip"), [.. UpdateDesk.Release[..^1], 1]); break;
            }
        };
        Assert.Null(service.PressInstall());
        await Pass(service);
        Assert.Empty(_desk.Installer.Started);
        Assert.Equal(("failed", "installer-failed"), (service.Now().State, service.Now().Problem?.Code));
        Assert.Contains(_desk.Log, l => l.Contains($"the installer of 2.2.1 was not started: {why}", StringComparison.Ordinal));
        Assert.False(File.Exists(_desk.InUpdate("request.json")));
    }

    [Theory]
    [InlineData("2.2.0", true, "failed", "interrupted")]
    [InlineData("2.2.0", false, "available", null)]   // the request still lies there: nothing began
    [InlineData("2.2.1", true, "current", null)]
    public async Task Install_NoResultAndNoTaskAfter15Minutes_IsOver(string runs, bool taken, string state, string? problem)
    {
        _desk.Installer.TakesRequest = taken;
        var service = await _desk.Offering();
        Assert.Null(service.PressInstall());
        await Pass(service);
        var next = _desk.Start(runs);
        _desk.Clock.Advance(TimeSpan.FromMinutes(14));
        await Pass(next);
        Assert.Equal("installing", next.Now().State);
        _desk.UpdateTask = ScheduledTaskState.Ready;
        _desk.Clock.Advance(TimeSpan.FromMinutes(1));
        await Pass(next);
        Assert.Equal("installing", next.Now().State);
        _desk.UpdateTask = null;
        _desk.Clock.Advance(TimeSpan.FromMinutes(5));
        await Pass(next);
        Assert.Equal((state, problem), (next.Now().State, next.Now().Problem?.Code));
    }

    [Fact]
    public async Task Install_ResultOfAnotherVersion_EndsNothing()
    {
        var service = await _desk.Offering();
        Assert.Null(service.PressInstall());
        await Pass(service);
        _desk.Result("updated", to: "2.1.9");
        await Pass(service);
        UpdateDesk.Put(_desk.InUpdate("result.json"), "{ half");
        await Pass(service);
        Assert.Equal("installing", service.Now().State);
        Assert.False(File.Exists(_desk.InUpdate("result.json")));
        Assert.DoesNotContain(_desk.Events, e => e.Kind is "updated");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task CheckOffOrDryRun_SendsNothing(bool updateCheck, bool dryRun)
    {
        string file = Path.Combine(_desk.Config.DataDir, "config.json");
        UpdateDesk.Put(file, $$"""{ "updateCheck": {{(updateCheck ? "true" : "false")}} }""");
        _desk.Config.UpdateCheck = StationConfig.Load(["--config", file, "--data-dir", _desk.Config.DataDir]).UpdateCheck;
        Assert.Equal(updateCheck, _desk.Config.UpdateCheck);
        _desk.Config.DryRun = dryRun;
        _desk.Save(Offered());   // what an earlier run saw, the automatic switch on
        _desk.Broker = V220;
        var service = await _desk.Offering();
        await service.RunAsync(CancellationToken.None).WaitAsync(Bound, TestContext.Current.CancellationToken);   // ends at once
        Assert.Equal(("off", null, false), Seen(service));
        Assert.Null(service.Now().Latest);
        Assert.Equal(("off", "off"), (service.PressInstall()?.Code, service.PressBroker()?.Code));
        Assert.Equal((0, 0), (_desk.Requests, _desk.Installer.Started.Count));
    }

    [Theory]
    [InlineData("task-rights", "read only")]
    [InlineData("task-rights", "not even read")]
    [InlineData("other-folder", "elsewhere")]
    [InlineData(null, "no task")]     // the installer registers it
    [InlineData(null, "no answer")]   // the registration itself will refuse
    public async Task CannotInstall_NamesTheReason(string? code, string what)
    {
        switch (what)
        {
            case "read only": _desk.MainAccess = ReadOnly; break;
            case "not even read": _desk.NoTasks = new Win32Exception(5); break;
            case "elsewhere": _desk.ProcessFolder = Path.Combine(_desk.Config.DataDir, "src"); break;
            case "no task": _desk.MainAccess = null; break;
            default: _desk.NoTasks = new Win32Exception(1722); break;   // RPC_S_SERVER_UNAVAILABLE
        }
        var service = await _desk.Offering();
        Assert.Equal((code is null ? "available" : "blocked", code, code is null), Seen(service));
        Assert.Equal("2.2.1", service.Now().Latest);
        Assert.NotNull(service.Now().NotesUrl);
        Assert.Equal(code, service.PressInstall()?.Code);
    }

    [Theory]
    [InlineData("D:(A;;FA;;;S-1-5-21-1-2-3-1001)", true)]
    [InlineData("D:(A;;GA;;;S-1-5-21-1-2-3-1001)", true)]
    [InlineData("D:(A;;0x1f01ff;;;S-1-5-32-545)", true)]   // through a group of this process
    [InlineData("D:(A;;FR;;;S-1-5-21-1-2-3-1001)(A;;0xd0116;;;S-1-5-32-545)(A;;FX;;;S-1-5-32-545)(A;;0x40;;;S-1-5-32-545)", true)]   // piece by piece
    [InlineData("D:(A;;FRFX;;;S-1-5-21-1-2-3-1001)", false)]
    [InlineData("D:(A;;FA;;;S-1-5-32-544)", false)]        // the administrators, whom this process is not one of
    [InlineData("D:(D;;FA;;;S-1-5-21-1-2-3-1001)", false)]
    [InlineData("O:S-1-5-21-1-2-3-1001", false)]
    [InlineData("D:(A;;0x1f019f;;;S-1-5-21-1-2-3-1001)", true)]   // as the installer takes it
    [InlineData("D:(A;;FA;;;S-1-5-21-1-2-3-1001)(D;;0x10000;;;S-1-5-32-545)", false)]   // a deny, as the installer takes it
    [InlineData("D:(A;IOOI;FA;;;S-1-5-21-1-2-3-1001)", false)]   // for what lies below, not for the task
    public void FullControl_IsReadFromTheAccessList(string sddl, bool full) =>
        Assert.Equal(full, BluettiWatcher.Install.Windows.TaskAccess.HasFullControl(sddl, new HashSet<string>(["S-1-5-21-1-2-3-1001", "S-1-5-32-545"], StringComparer.Ordinal)));

    [Fact]
    public async Task CannotInstall_PutRight_IsSeenWithinTheHour()
    {
        _desk.MainAccess = ReadOnly;
        var service = await _desk.Offering();
        _desk.MainAccess = TestTask.Sddl;
        await Pass(service);
        Assert.Equal("blocked", service.Now().State);
        _desk.Clock.Advance(TimeSpan.FromHours(1));
        await Pass(service);
        Assert.Equal(("available", null, true), Seen(service));
    }

    [Fact]
    public async Task Automatic_SwitchOn_InstallsWithoutAPress()
    {
        var service = _desk.Start();
        Assert.Null(service.SetAuto(true));
        Assert.True(service.Now().Auto);
        _desk.Clock.Advance(TimeSpan.FromMinutes(10));
        await Pass(service);
        Assert.Equal("installing", service.Now().State);
        Assert.Single(_desk.Installer.Started);
        Assert.True(_desk.Installer.Request.GetProperty("auto").GetBoolean());
        Assert.Equal(V221, _desk.State.AutoRun);
    }

    [Fact]
    public async Task Automatic_SwitchedOffDuringTheDownload_EndsItUnused()
    {
        var service = _desk.Start();
        Assert.Null(service.SetAuto(true));
        _desk.ZipAnswer = () =>
        {
            Assert.Null(service.SetAuto(false));
            return Bytes(UpdateDesk.Release);
        };
        _desk.Clock.Advance(TimeSpan.FromMinutes(10));
        await Pass(service);
        Assert.Empty(_desk.Installer.Started);
        Assert.Equal(("available", null, true), Seen(service));
        Assert.Equal((null, null, null), (_desk.State.Attempt, _desk.State.AutoRun, _desk.State.Failed));
        Assert.Contains(_desk.Log, l => l.Contains("the automatic update was turned off", StringComparison.Ordinal));   // at once, not after the whole download
    }

    [Fact]
    public async Task Automatic_MainsLostDuringTheDownload_InstallsNothing()
    {
        var service = _desk.Start();
        Assert.Null(service.SetAuto(true));
        _desk.ZipAnswer = () =>
        {
            _desk.Reading = Fx.Bat(60);
            return Bytes(UpdateDesk.Release);
        };
        _desk.Clock.Advance(TimeSpan.FromMinutes(10));
        await Pass(service);
        Assert.Empty(_desk.Installer.Started);
        Assert.Equal((null, null, null), (_desk.State.Attempt, _desk.State.AutoRun, _desk.State.Failed));
    }

    // Only folders named like a version are this program's; the zip of the running one waits for the broker.
    [Fact]
    public async Task Leftovers_AreRemovedOnlyWithoutTheTask()
    {
        foreach (string folder in new[] { @"2.2.0\pkg", "2.1.0", "keep", "2.1", "02.1.0", "2.1.0.0" }) Directory.CreateDirectory(_desk.InUpdate(folder));
        _desk.Broker = new Version(2, 1, 9);
        _desk.UpdateTask = ScheduledTaskState.Ready;
        var service = await _desk.Offering();
        Assert.Equal(6, Directory.GetDirectories(_desk.InUpdate()).Length);
        _desk.UpdateTask = null;
        _desk.Clock.Advance(TimeSpan.FromHours(1));
        await Pass(service);
        Assert.Equal(["02.1.0", "2.1", "2.1.0.0", "2.2.0", "keep"], Directory.GetDirectories(_desk.InUpdate()).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.False(Directory.Exists(_desk.InUpdate("2.2.0", "pkg")));
        _desk.Broker = V220;
        _desk.Clock.Advance(TimeSpan.FromHours(1));
        await Pass(service);
        Assert.False(Directory.Exists(_desk.InUpdate("2.2.0")));
    }

    [Fact]
    public async Task Run_AFault_IsLoggedAndTheNextReadingGoesOn()
    {
        var said = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _desk.Fault = new InvalidOperationException("broken");
        _desk.Said = text => { if (text.Contains("InvalidOperationException: broken", StringComparison.Ordinal)) said.TrySetResult(); };
        _desk.Latest = () =>
        {
            asked.TrySetResult();
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        };
        var service = _desk.Start();
        _desk.Clock.Advance(TimeSpan.FromMinutes(10));
        using var stop = new CancellationTokenSource();
        var run = service.RunAsync(stop.Token);
        await said.Task.WaitAsync(Bound, TestContext.Current.CancellationToken);
        _desk.Fault = null;
        service.AfterPoll();
        await asked.Task.WaitAsync(Bound, TestContext.Current.CancellationToken);
        await stop.CancelAsync();
        await run.WaitAsync(Bound, TestContext.Current.CancellationToken);
    }
    [Fact]
    public async Task Run_StoppedDuringADownload_LeavesNoAttemptAndNoFiles()
    {
        var service = await _desk.Offering();
        using var stop = new CancellationTokenSource();
        _desk.ZipAnswer = () =>
        {
            stop.Cancel();
            return Bytes(UpdateDesk.Release);
        };
        Assert.Null(service.PressInstall());
        await service.RunAsync(stop.Token).WaitAsync(Bound, TestContext.Current.CancellationToken);
        Assert.True(stop.IsCancellationRequested);
        Assert.Empty(_desk.Installer.Started);
        Assert.Null(_desk.State.Attempt);
        Assert.False(Directory.Exists(_desk.InUpdate("2.2.1")));
    }
}
