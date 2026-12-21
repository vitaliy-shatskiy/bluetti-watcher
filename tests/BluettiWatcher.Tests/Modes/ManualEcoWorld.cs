using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BluettiWatcher.Modes;
using BluettiWatcher.Modes.Broker;
using BluettiWatcher.Modes.Modules;
using BluettiWatcher.PowerMode;

namespace BluettiWatcher.Tests.Modes;

/// <summary>
/// One simulated PC both writers share: the active plan, the GPU limit and the end task are files that the switch reaches
/// through stand-in commands and the engine through the production modules. Nothing real is read or written.
/// </summary>
internal sealed class ManualEcoWorld : IDisposable
{
    public const string Balanced = PowerModeSwitch.BalancedPlan;
    public const string Saver = PowerModeSwitch.SaverPlan;
    public const string High = PowerModeSwitch.HighPlan;
    public const string DefaultWatts = "300";
    public const string CapWatts = "150";

    private readonly string _dir = Directory.CreateTempSubdirectory("bw-manual-eco-").FullName;
    private readonly string _prefix = "BwTest" + Guid.NewGuid().ToString("N");
    private readonly bool _normalSetsPlan;
    private ModesEngine _engine;

    /// <param name="normalSetsPlan">The built-in Normal sets the Balanced plan.</param>
    /// <param name="plan">The plan active at first.</param>
    /// <param name="start">The world's time; a world whose flag a real service reads takes the PC's.</param>
    public ManualEcoWorld(bool normalSetsPlan = true, string plan = Balanced, DateTimeOffset? start = null)
    {
        _normalSetsPlan = normalSetsPlan;
        Clock = new(start ?? new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.FromHours(3)));
        Config = new StationConfig
        {
            DataDir = Path.Combine(_dir, "data"),
            PowerMode = new PowerModeConfig { FlagPath = Path.Combine(_dir, "flag", "power-mode.json"), Mutex = "Local\\" + _prefix, TaskPrefix = _prefix },
        };
        Directory.CreateDirectory(Config.DataDir);
        Sim = Directory.CreateDirectory(Path.Combine(_dir, "sim")).FullName;
        Plan = plan;
        Watts = DefaultWatts;
        File.WriteAllText(Path.Combine(Sim, "powercfg.cmd"), PowercfgCmd);
        File.WriteAllText(Path.Combine(Sim, "nvidia-smi.cmd"), NvidiaSmiCmd);
        File.WriteAllText(Path.Combine(Sim, "schtasks.cmd"), SchtasksCmd);
        Broker = new FileBroker(this);
        Env = new Dictionary<string, string>(Config.PowerModeEnvironment, StringComparer.Ordinal)
        {
            ["POWER_MODE_TEST"] = "1",
            ["POWER_MODE_ELEVATED"] = "1",
            ["POWER_MODE_POWERCFG"] = Path.Combine(Sim, "powercfg.cmd"),
            ["POWER_MODE_NVIDIASMI"] = Path.Combine(Sim, "nvidia-smi.cmd"),
            ["POWER_MODE_SCHTASKS"] = Path.Combine(Sim, "schtasks.cmd"),
        };
        new ModesStore(Config.DataDir).Save(Settings());
        _engine = NewEngine();
    }

    public StationConfig Config { get; }
    public string Sim { get; }
    public Dictionary<string, string> Env { get; }
    public FileBroker Broker { get; }
    public ManualClock Clock { get; }
    public List<string> Log { get; } = [];
    public List<string> Events { get; } = [];
    public ModesEngine Engine => _engine;
    /// <summary>The station's emergency level is reached in the cut that is on.</summary>
    public bool Emergency { get; set; }

    public string Plan { get => Read("active.txt"); set => Write("active.txt", value); }
    public string Watts { get => Read("gpu.txt"); set => Write("gpu.txt", value); }
    public string FlagText => File.Exists(Config.FlagFile) ? File.ReadAllText(Config.FlagFile) : "";
    public bool EndTask => File.Exists(EndTaskFile);

    private string EndTaskFile => Path.Combine(Sim, $"task-{_prefix}End.xml");

    private string Read(string name) => File.ReadAllText(Path.Combine(Sim, name)).Trim();

    private void Write(string name, string value) => File.WriteAllText(Path.Combine(Sim, name), value + "\r\n");

    /// <summary>The flag as its readers hear it at the world's clock.</summary>
    public PmFlag Flag => PowerModeSwitch.ParseFlag(FlagText, new PmFlag(), Clock.Now) ?? throw new InvalidOperationException("the flag is not valid: " + FlagText);

    private ModesSettings Settings()
    {
        var s = BuiltInModes.Defaults(180, 180);
        return s with
        {
            Modes = [.. s.Modes.Select(m => m.Id switch
            {
                BuiltInModes.Eco => m with { Actions = [.. m.Actions.Select(a => a.TypeId == BuiltInModes.GpuLimitType ? a with { Enabled = true } : a)] },
                BuiltInModes.Normal when !_normalSetsPlan => m with { Actions = [] },
                _ => m,
            })],
        };
    }

    private ModesEngine NewEngine()
    {
        var engine = new ModesEngine(Config,
            new ModuleRegistry([new PowerPlanModule(new FileSchemes(this)), new GpuPowerLimitModule(new FileSmi(this), Broker)]),
            new ModesStore(Config.DataDir), new ModeJournal(Path.Combine(Config.DataDir, ModeJournal.FileName)), ManualEcoWriter.New(this), Clock, Log.Add,
            (kind, detail) => Events.Add($"{kind}: {detail}"));
        engine.Start(Clock.Now.AddDays(-1));
        return engine;
    }

    /// <summary>The service dies and starts again on the same files.</summary>
    public void Restart()
    {
        _engine.Dispose();
        _engine = NewEngine();
    }

    /// <summary>One poll of the engine, mains confirmed on or off for an hour.</summary>
    public Task StepAsync(bool mains) =>
        _engine.StepAsync(new SelectorInput(mains, TimeSpan.FromHours(1), 80, null, Clock.GetLocalNow()), Emergency, TestContext.Current.CancellationToken);

    /// <summary>The switch as an old or cut-off command line runs it: straight on the machine and the flag.</summary>
    public (int Code, string Out) Switch(params string[] args)
    {
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        using var sw = new PowerModeSwitch(Env, text, time: Clock);
        int code = sw.Run([.. args, "-Path", Config.FlagFile]);
        return (code, text.ToString());
    }

    /// <summary>The flag's folder as the switch makes it (its own ACL), with nothing in it.</summary>
    public string MakeFlagFolder()
    {
        Config.Port = 1;   // written and withdrawn again: nothing is ever asked there
        using (var published = new PublishedService(Config)) Assert.Null(published.Publish());
        return Path.GetDirectoryName(Config.FlagFile) ?? "";
    }

    /// <summary>A manual eco of 30 minutes by the switch itself.</summary>
    public void DirectEco()
    {
        var (code, output) = Switch("eco", "-For", "30");
        Assert.True(code == 0, output);
    }

    /// <summary>Past the eco's end; the end task runs if it is still registered.</summary>
    public void PassTheEnd()
    {
        Clock.Now = Clock.Now.AddMinutes(31);
        if (!EndTask) return;
        string until = Regex.Match(File.ReadAllText(EndTaskFile, System.Text.Encoding.Unicode), @"-TaskUntil (\S+?)<", RegexOptions.None, TimeSpan.FromSeconds(1)).Groups[1].Value;
        var (code, output) = Switch("end", "-TaskUntil", until);
        Assert.True(code == 0, output);
    }

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private const string PowercfgCmd = """
        @echo off
        set /p A=<"%~dp0active.txt"
        if "%~1"=="/list" goto list
        if "%~1"=="/setactive" goto set
        if "%~1"=="/overlaysetactive" exit /b 0
        exit /b 1
        :set
        >"%~dp0active.txt" echo %~2
        exit /b 0
        :list
        call :one 381b4222-f694-41f0-9685-ff5bb260df2e Balanced
        call :one a1841308-3541-4fab-bc81-f71556f20b4a Saver
        call :one 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c High
        exit /b 0
        :one
        if "%~1"=="%A%" (echo Power Scheme GUID: %~1  ^(%~2^) *) else (echo Power Scheme GUID: %~1  ^(%~2^))
        exit /b 0
        """;

    // cmd splits arguments on = and , as well: %3 is the second field of a query.
    private const string NvidiaSmiCmd = """
        @echo off
        set /p W=<"%~dp0gpu.txt"
        if "%~1"=="-pl" goto set
        if "%~3"=="power.min_limit" (echo %W%.00, 150.00, 340.00) else (echo %W%.00)
        exit /b 0
        :set
        >"%~dp0gpu.txt" echo %~2
        exit /b 0
        """;

    private const string SchtasksCmd = """
        @echo off
        set F=%~dp0task-%~3.xml
        if "%~1"=="/create" (copy /y "%~5" "%F%" >nul & exit /b 0)
        if not exist "%F%" exit /b 1
        if "%~1"=="/delete" del "%F%"
        exit /b 0
        """;

    /// <summary>The engine's power plans over the same file.</summary>
    private sealed class FileSchemes(ManualEcoWorld world) : IPowerSchemes
    {
        public IReadOnlyList<PowerPlan>? ListPlans() => [new(Guid.Parse(Balanced), "Balanced"), new(Guid.Parse(Saver), "Saver"), new(Guid.Parse(High), "High")];

        public Guid? ActivePlan() => Guid.Parse(world.Plan);

        public string? SetActivePlan(Guid plan)
        {
            world.Plan = plan.ToString("D");
            return null;
        }

        public uint? ReadValue(Guid plan, PowerSetting setting, PowerSource source) => null;

        public string? WriteValue(Guid plan, PowerSetting setting, PowerSource source, uint value) => "not simulated";
    }

    private sealed class FileSmi(ManualEcoWorld world) : INvidiaSmi
    {
        public Task<GpuQuery> QueryAsync(CancellationToken ct) =>
            Task.FromResult(GpuQuery.Of([new GpuInfo("0", "GPU", double.Parse(world.Watts, CultureInfo.InvariantCulture), 150, 350, 340)]));

        public Task<string?> SetPowerLimitAsync(string gpu, double watts, CancellationToken ct) => Task.FromResult<string?>("not simulated");
    }

    /// <summary>The admin broker over the same GPU file; <see cref="Refuses"/> = none is installed.</summary>
    internal sealed class FileBroker(ManualEcoWorld world) : IAdminBroker
    {
        private TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Refuses { get; set; }

        /// <summary>Awaited before a write: a slow broker.</summary>
        public Task Hold
        {
            get;
            set
            {
                field = value;
                _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        } = Task.CompletedTask;

        /// <summary>A write was asked for since <see cref="Hold"/> was set.</summary>
        public Task Reached => _reached.Task;

        public async Task<BrokerResult> RunAsync(string operation, JsonObject args, CancellationToken ct)
        {
            _reached.TrySetResult();
            await Hold.WaitAsync(ct);
            if (Refuses) return new BrokerResult(false, "no broker", null);
            world.Watts = args["watts"]!.GetValue<double>().ToString(CultureInfo.InvariantCulture);
            return new BrokerResult(true, null, null);
        }
    }
}
