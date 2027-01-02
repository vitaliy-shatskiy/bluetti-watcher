using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using BluettiWatcher.DtekWatcher;
using BluettiWatcher.Io;
using BluettiWatcher.Io.Ble;

namespace BluettiWatcher;

/// <summary>Thresholds, times and paths. Defaults, then <c>config.json</c> in the data directory, then the command line.</summary>
internal sealed class StationConfig
{
    private static readonly string LocalAppData = KnownFolders.LocalAppData;

    /// <summary>The station's Bluetooth address; not set = the station picked on the page (<c>station.json</c>), or the cloud alone.</summary>
    public string? Mac { get; set; }
    public string Type { get; set { field = value; TypeSet = true; } } = "AC200PL";

    /// <summary>config.json (or code) named the type: <see cref="Type"/> is not the default stand-in.</summary>
    [JsonIgnore]
    public bool TypeSet { get; private set; }
    /// <summary>Configured battery capacity in Wh; null/omitted falls back to <see cref="ModelCapacityWh"/>. Explicit 0 or negative is treated as unknown.</summary>
    public int? CapacityWh { get; set { field = value; CapacityWhSet = value.HasValue; } }

    /// <summary>config.json (or code) gave a non-null <see cref="CapacityWh"/> value (including 0 or negative, which blocks model fallback).</summary>
    [JsonIgnore]
    public bool CapacityWhSet { get; private set; }

    private int _pageCapacityWh;

    /// <summary>The battery capacity saved on the page (<c>capacity.json</c>); null = none. Wins over config.json and the model table.</summary>
    [JsonIgnore]
    public int? PageCapacityWh
    {
        get { int v = Volatile.Read(ref _pageCapacityWh); return v > 0 ? v : null; }
        set => Volatile.Write(ref _pageCapacityWh, value is > 0 ? value.Value : 0);
    }

    /// <summary>Nominal battery capacity in Wh from <see cref="StationCapacities"/> for the active <see cref="Station"/> model; null when modular or unknown.</summary>
    [JsonIgnore]
    public int? ModelCapacityWh => StationCapacities.For(Station.Model);

    /// <summary>Resolved battery capacity in Wh: page override, else explicit config value (non-positive stays null), else <see cref="ModelCapacityWh"/>.</summary>
    [JsonIgnore]
    public int? EffectiveCapacityWh
    {
        get
        {
            if (PageCapacityWh is { } page) return page;
            if (CapacityWhSet) return CapacityWh is > 0 ? CapacityWh : null;
            return ModelCapacityWh;
        }
    }

    /// <summary>Where <see cref="EffectiveCapacityWh"/> comes from: <c>page</c>, <c>config</c>, <c>model</c>, or <c>unknown</c>.</summary>
    [JsonIgnore]
    public string CapacitySource
    {
        get
        {
            if (PageCapacityWh is not null) return "page";
            if (CapacityWhSet) return CapacityWh is > 0 ? "config" : "unknown";
            return ModelCapacityWh is not null ? "model" : "unknown";
        }
    }
    public double Efficiency { get; set; } = 0.85;
    /// <summary>The battery time comes from the SOC drop over the readings off mains within this many minutes.</summary>
    public int RateWindowMin { get; set; } = 60;
    /// <summary>The least SOC drop, points, the measured rate needs; with less the efficiency formula stands.</summary>
    public double RateMinDrop { get; set; } = 3;
    /// <summary>The least span, minutes, the measured rate needs; with less the efficiency formula stands.</summary>
    public int RateMinSpanMin { get; set; } = 20;
    /// <summary>
    /// The battery time from a loss model fitted to this station's own discharges (idle draw and proportional loss, shrunk
    /// toward <see cref="Efficiency"/>), with a P10-P90 range; false = the measured rate and the efficiency formula alone.
    /// </summary>
    public bool FittedRuntime { get; set; } = true;

    public int PollSec { get; set; } = 60;
    public int FastPollSec { get; set; } = 60;
    public double FastBelow { get; set; } = 25;
    public double EmergencyAt { get; set; } = 20;
    public double StopAt { get; set; } = 10;
    public double WarnAt { get; set; } = 7;
    public double HibernateAt { get; set; } = 5;
    public int AgreeSec { get; set; } = 90;
    public int HibernateAfterWarnSec { get; set; } = 180;
    /// <summary>After a rebase in the cut, hibernate needs this long at or under hibernateAt, counted from the latest rebase.</summary>
    public int RebaseHibernateConfirmSec { get; set; } = 600;
    /// <summary>
    /// A reading accepted after a silence whose SOC change is over the rate applied to at most this many seconds (10 points
    /// by default) counts as a rebase for hibernate.
    /// </summary>
    public int JumpWindowSec { get; set; } = 120;
    public int MainsLostSec { get; set; } = 180;
    public int MainsBackSec { get; set; } = 180;
    public int MaxGapSec { get; set; } = 600;
    public double SocRatePerMin { get; set; } = 5;
    public double SocJumpFloor { get; set; } = 3;
    public int SilentAfter { get; set; } = 3;
    /// <summary>The battery reading goes into the flag at least this often while on battery (the hook hears it for 15 minutes).</summary>
    public int BatteryRefreshSec { get; set; } = 600;

    public int Port { get; set; } = 18940;
    /// <summary>How long a start waits for the instance before it (a task restart) to let go of the port's lock.</summary>
    public int LockWaitSec { get; set; } = 30;
    public string DataDir { get; set; } = Path.Combine(LocalAppData, "bluetti-watcher");
    /// <summary>The time limit of one Bluetooth read (connect, every request, disconnect), seconds.</summary>
    public int ReaderTimeoutSec { get; set; } = 30;
    /// <summary>A station temperature (V2 registers 1151-1153) above this, °C, writes a station-hot event; it re-arms 5 °C under it.</summary>
    public int StationTempHighC { get; set; } = 60;
    /// <summary>Ignored: read only so that an old config.json (from the Python reader) loads and the start log names it.</summary>
    public string? BleBackend { get; set; }
    /// <summary>Ignored, as is the old <c>--reader</c> flag: as <see cref="BleBackend"/>.</summary>
    public string? ReaderPath { get; set; }
    /// <summary>The power-mode switch: its script and the live names it shares with the watcher.</summary>
    public PowerModeConfig PowerMode { get; set => field = value ?? new PowerModeConfig(); } = new();
    /// <summary>Alias of <c>powerMode.flagPath</c>; <c>powerMode.flagPath</c> wins when both are set.</summary>
    public string? FlagPath { get; set; }
    public string PwshPath { get; set; } = "pwsh.exe";
    /// <summary>The timeout of a power-mode switch or wake-task command, seconds; kept within 1 to 600.</summary>
    public int PowerModeTimeoutSec { get; set => field = Math.Clamp(value, MinTimeoutSec, MaxTimeoutSec); } = 60;
    /// <summary>The timeout of an <see cref="Actions"/> entry, seconds; kept within 1 to 600.</summary>
    public int ActionTimeoutSec { get; set => field = Math.Clamp(value, MinTimeoutSec, MaxTimeoutSec); } = 30;
    public const int MinTimeoutSec = 1;
    public const int MaxTimeoutSec = 600;
    /// <summary>
    /// Optional commands run when the watcher enters a state: keys <c>eco</c>, <c>emergency</c>, <c>stop</c>,
    /// <c>hibernate-warn</c>, <c>normal</c>, and the alert <c>grid-voltage-high</c>; each value is an executable and its arguments, run without a shell.
    /// </summary>
    public Dictionary<string, string>? Actions { get; set; }
    public int RawRetentionDays { get; set; } = 30;
    /// <summary>Logs every power-mode command and hibernation instead of running it.</summary>
    public bool DryRun { get; set; }
    /// <summary>
    /// After each poll the process's pages leave its working set (the Task Manager "Memory" column drops under 1 MB);
    /// commit is unchanged and the pages fault back in at the next poll. false = keep them.
    /// </summary>
    public bool TrimWorkingSet { get; set; } = true;
    /// <summary>The notification-area icon and the Windows notifications (README, Using it); false or <c>--no-tray</c> = none.</summary>
    public bool Tray { get; set; } = true;
    /// <summary>The daily look for a newer release on GitHub, and with it the update from the page; false = no request at all.</summary>
    public bool UpdateCheck { get; set; } = true;

    /// <summary>
    /// A hibernation during a cut arms the wake task this many minutes ahead (10 to 1440); 0 = off, the default until the
    /// user has seen this PC wake from hibernation by the timer (README, Optional modules).
    /// </summary>
    public int WakeEveryMinutes { get; set; }
    /// <summary>After the timer woke the PC: with no accepted reading for this many seconds (60 to 3600), it hibernates again.</summary>
    public int WakeReadSec { get; set; } = 300;
    /// <summary>
    /// At or under this battery percent (0..hibernateAt; 0 = no floor) a hibernation arms no wake: the wakes must not drain
    /// the station. Not set: hibernateAt - 5, at least 0.
    /// </summary>
    public double? WakeFloorPercent { get; set; }
    /// <summary>The wake task the installation registers (disabled, WakeToRun, a no-op as the current user).</summary>
    public string WakeTaskName { get; set; } = "BluettiWatcherWake";

    /// <summary>
    /// Where readings come from (design.md §4 Reading source): auto (Bluetooth, the cloud when it misses), bluetooth (never
    /// the cloud) or cloud (never Bluetooth). Not set = auto, or bluetooth when <see cref="CloudEnabled"/> is false. The page's
    /// choice (<see cref="PageSource"/>) wins over it.
    /// </summary>
    public ReadingSource? ReadingSource { get; set; }

    private volatile int _pageSource = -1;

    /// <summary>The page's choice, saved in reading-source.json; null = none. Read at every poll: a change needs no restart.</summary>
    [JsonIgnore]
    public ReadingSource? PageSource
    {
        get => _pageSource < 0 ? null : (ReadingSource)_pageSource;
        set => _pageSource = value is { } v ? (int)v : -1;
    }

    /// <summary>The source the old single choice names: the page's, then <c>readingSource</c>, then <c>cloudEnabled: false</c> = bluetooth, else auto.</summary>
    private ReadingSource LegacySource => PageSource ?? ReadingSource ?? (CloudEnabled == false ? BluettiWatcher.ReadingSource.Bluetooth : BluettiWatcher.ReadingSource.Auto);

    private volatile string[]? _pageEnabled;

    /// <summary>
    /// The page's per-source switches (reading-source.json <c>{"enabled": [...]}</c>), the ids of the sources switched on;
    /// null = none saved, the old single choice applies. Wins over <see cref="PageSource"/>. Read at every poll.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<string>? PageEnabled
    {
        get => _pageEnabled;
        set => _pageEnabled = value is null ? null : [.. value];
    }

    private volatile StationIdentity? _pageStation;

    /// <summary>The station saved on the page (station.json); null = none, config.json's mac and type apply. Read at every poll.</summary>
    [JsonIgnore]
    public StationIdentity? PageStation
    {
        get => _pageStation;
        set => _pageStation = value;
    }

    /// <summary>The station identity every consumer reads: the page's station, else config.json's mac and type.</summary>
    [JsonIgnore]
    public StationIdentity Station => _pageStation ?? ConfigStation;

    /// <summary>config.json's mac and type: the station when none is saved on the page.</summary>
    [JsonIgnore]
    public StationIdentity ConfigStation => new(NonEmpty(Mac) ?? "", Type);

    private long _choiceGeneration;

    /// <summary>Raised by every switch and station change: a reading of a poll started under an older one is dropped. 0 at start.</summary>
    [JsonIgnore]
    public long ChoiceGeneration => Interlocked.Read(ref _choiceGeneration);

    public void BumpChoice()
    {
        Interlocked.Increment(ref _choiceGeneration);
        BumpRuntime();
    }

    private long _runtimeGeneration;

    /// <summary>
    /// Raised with every <see cref="ChoiceGeneration"/> and by a capacity change: the battery-time data kept in memory is read
    /// again. A capacity change leaves a reading in flight alone, so it never costs the hibernate decision a poll.
    /// </summary>
    [JsonIgnore]
    public long RuntimeGeneration => Interlocked.Read(ref _runtimeGeneration);

    public void BumpRuntime() => Interlocked.Increment(ref _runtimeGeneration);

    private readonly Lock _choiceLock = new();

    /// <summary>
    /// One switch or station save at a time: <paramref name="save"/> writes the file (an IOException or
    /// UnauthorizedAccessException leaves everything as it was), <paramref name="apply"/> sets the value in memory, the
    /// generation is raised. True when the station identity (address, model) changed.
    /// </summary>
    internal bool SaveChoice(Action save, Action apply)
    {
        ArgumentNullException.ThrowIfNull(save);
        ArgumentNullException.ThrowIfNull(apply);
        lock (_choiceLock)
        {
            var before = Station;
            save();
            apply();
            BumpChoice();
            return !before.SameStation(Station);
        }
    }

    /// <summary>One capacity save at a time, never beside a station save: the file by <paramref name="save"/> (it throws = nothing changed), then the value.</summary>
    internal void SaveCapacity(Action save, int? capacityWh)
    {
        ArgumentNullException.ThrowIfNull(save);
        lock (_choiceLock)
        {
            save();
            PageCapacityWh = capacityWh;
            BumpRuntime();
        }
    }

    /// <summary>The source in force as the old single choice: switches both on = auto, one on = that one (none on reads as bluetooth; see <see cref="SourceName"/>).</summary>
    [JsonIgnore]
    public ReadingSource Source
    {
        get
        {
            if (_pageEnabled is not { } on) return LegacySource;
            if (!on.Contains(SourceModule.CloudId)) return BluettiWatcher.ReadingSource.Bluetooth;
            return on.Contains(SourceModule.BluetoothId) ? BluettiWatcher.ReadingSource.Auto : BluettiWatcher.ReadingSource.Cloud;
        }
    }

    /// <summary>auto | bluetooth | cloud as the API spells them; off when every source is switched off.</summary>
    [JsonIgnore]
    public string SourceName => SourcesOff ? "off" : ReadingSourceFile.Name(Source);

    /// <summary>Bluetooth may be opened: switched on on the page, or the old choice is not cloud.</summary>
    [JsonIgnore]
    public bool BluetoothOn => _pageEnabled is { } on ? on.Contains(SourceModule.BluetoothId) : LegacySource != BluettiWatcher.ReadingSource.Cloud;

    /// <summary>Every source is switched off on the page: the service runs without a station (no poll, no automatic action).</summary>
    [JsonIgnore]
    public bool SourcesOff => _pageEnabled is { Length: 0 };

    /// <summary>The BLUETTI cloud fallback when Bluetooth misses (design.md §4 Cloud fallback): not set = on when the token file exists; false = off. Read under the auto source only.</summary>
    public bool? CloudEnabled { get; set; }
    /// <summary>The cloud token file; not set = cloud-token.json in the data directory.</summary>
    public string? CloudTokenPath { get; set; }
    /// <summary>A cloud reading off mains at or over this AC load, W, whose SOC has not moved for <see cref="StaleAfterMin"/> is stale (design.md §4 AC9).</summary>
    public double StaleLoadW { get; set; } = 100;
    /// <summary>Minutes an unchanged cloud SOC under load off mains takes to count as stale; 0 or less = no stale check.</summary>
    public int StaleAfterMin { get; set; } = 30;
    /// <summary>Gaps in the history filled from the cloud's own 5-minute history (design.md §4a): not set = on with the cloud fallback; false = off.</summary>
    public bool? CloudHistory { get; set; }
    /// <summary>
    /// When the device list holds no live state (all zero), the cloud history's newest point is the reading while it is at
    /// most this many minutes old (design.md §4 AC2b); 0 or less = never.
    /// </summary>
    public int CloudHistoryMaxAgeMin { get; set; } = 10;
    /// <summary>
    /// The cloud's live state (getDeviceLastAlive) is a reading while its timestamp is at most this many seconds off the
    /// clock (design.md §4 AC2); older, or 0 or less, = no live state, so the history stand-in (AC2b) is asked.
    /// </summary>
    public int CloudLiveMaxAgeSec { get; set; } = 120;

    public const string DefaultMutex = "Local\\BluettiWatcherPowerMode";
    public const string DefaultTaskPrefix = "BluettiWatcherEco";

    /// <summary>The flag file: <c>powerMode.flagPath</c>, then the top-level <c>flagPath</c>, then %ProgramData%\BluettiWatcher\power-mode.json.</summary>
    [JsonIgnore]
    public string FlagFile => NonEmpty(PowerMode.FlagPath) ?? NonEmpty(FlagPath)
        ?? Path.Combine(KnownFolders.ProgramData, "BluettiWatcher", "power-mode.json");

    /// <summary>The switch script; not set = <c>&lt;exe dir&gt;\..\power-mode\power-mode.ps1</c>.</summary>
    [JsonIgnore]
    public string PowerModeScript => NonEmpty(PowerMode.Script) ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "power-mode", "power-mode.ps1"));

    [JsonIgnore]
    public string PowerModeMutex => NonEmpty(PowerMode.Mutex) ?? DefaultMutex;

    /// <summary>
    /// Set when a flag file is configured (<c>powerMode.flagPath</c> or the top-level alias) but the mutex is left at the default:
    /// a power-mode switch installed elsewhere then has to use the same mutex. Null otherwise.
    /// </summary>
    [JsonIgnore]
    public string? MutexWarning => (NonEmpty(PowerMode.FlagPath) ?? NonEmpty(FlagPath)) is not null && NonEmpty(PowerMode.Mutex) is null
        ? "flagPath set but powerMode.mutex is the default; a power-mode switch installed elsewhere must use the same mutex"
        : null;

    [JsonIgnore]
    public string PowerModeTaskPrefix => NonEmpty(PowerMode.TaskPrefix) ?? DefaultTaskPrefix;

    /// <summary>The environment every power-mode child gets: the live names the watcher itself uses.</summary>
    [JsonIgnore]
    public IReadOnlyDictionary<string, string> PowerModeEnvironment => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["POWER_MODE_FILE"] = FlagFile,
        ["POWER_MODE_MUTEX"] = PowerModeMutex,
        ["POWER_MODE_TASK_PREFIX"] = PowerModeTaskPrefix,
        ["POWER_MODE_EXTRA_READERS"] = string.Join(',', ExtraReaders),
    };

    /// <summary>The accounts <c>powerMode.extraReaders</c> names, in order; empty when none is set or any name is invalid (all or nothing).</summary>
    [JsonIgnore]
    public IReadOnlyList<string> ExtraReaders => ExtraReadersProblem is null ? [.. PowerMode.ExtraReaders] : [];

    /// <summary>The invalid names in <c>powerMode.extraReaders</c>, named; null when all are valid. Allowed: letters, digits, <c>_ . -</c> and space, 1 to 64 characters.</summary>
    [JsonIgnore]
    public string? ExtraReadersProblem
    {
        get
        {
            var bad = PowerMode.ExtraReaders.Where(n => !ValidReaderName(n)).ToList();
            return bad.Count == 0 ? null : $"powerMode.extraReaders: invalid account name {string.Join(", ", bad.Select(n => $"\"{n}\""))} (letters, digits, _ . - and space, 1 to 64 characters); no extra readers are passed";
        }
    }

    /// <summary>1 to 64 ASCII letters, digits, <c>_ . -</c> or space. A plain loop: a Regex here added 668 KB to the exe.</summary>
    private static bool ValidReaderName(string? name)
    {
        if (name is null || name.Length is 0 or > 64) return false;
        return name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-' or ' ');
    }

    /// <summary>Why the service is not fully configured (shown on /api/health); null when nothing is wrong.</summary>
    [JsonIgnore]
    public string? ConfigProblem
    {
        get
        {
            if (SourcesOff) return Join(IntervalProblem, ExtraReadersProblem);
            string? mac = CloudOnly ? null : MacProblem;
            return Join(IntervalProblem, Join(Join(mac, BluetoothProblem), ExtraReadersProblem));
        }
    }

    /// <summary>A maxGapSec too short for the poll interval, raised at load (<see cref="CheckIntervals"/>); null when it fits.</summary>
    [JsonIgnore]
    public string? IntervalProblem { get; private set; }

    private static string? Join(string? a, string? b)
    {
        if (a is null) return b;
        return b is null ? a : a + "; " + b;
    }

    /// <summary>
    /// Why nothing is polled: no address, or a station Bluetooth cannot read and no cloud fallback; null when polling can
    /// run. A model Bluetooth does not read is polled through the cloud alone when the cloud fallback is on.
    /// </summary>
    [JsonIgnore]
    public string? PollProblem
    {
        get
        {
            if (SourcesOff) return NothingSwitchedOn;
            if (CloudOnly) return null;
            return MacProblem ?? BluetoothProblem;
        }
    }

    public const string NothingSwitchedOn = "every reading source is switched off on the page";

    /// <summary>
    /// The cloud alone reads the station: Bluetooth is switched off, or the model is not one Bluetooth reads, or (signed in)
    /// no station address Bluetooth can use is set; and the cloud is on.
    /// </summary>
    [JsonIgnore]
    public bool CloudOnly => CloudOn && (!BluetoothOn || !BleModels.TryGet(Station.Model, out _) || (File.Exists(CloudTokenFile) && (MacProblem ?? BluetoothReadProblem) is not null));

    /// <summary>
    /// Why Bluetooth cannot read this station: a model that is not one of the 29 IoT V1 and V2 models (an unknown name), or an address it cannot parse. Null when it can (a missing address is <see cref="MacProblem"/>).
    /// </summary>
    [JsonIgnore]
    public string? BluetoothProblem => BluetoothOn ? BluetoothReadProblem : null;   // switched off: Bluetooth is never opened

    /// <summary><see cref="BluetoothProblem"/> whether or not Bluetooth is switched on.</summary>
    [JsonIgnore]
    public string? BluetoothReadProblem
    {
        get
        {
            string models = string.Join(", ", BleModels.Names);
            string cloud = CloudOn ? "the cloud fallback alone reads it" : "only the cloud fallback can read it (README, Optional modules)";
            var station = Station;
            if (!BleModels.TryGet(station.Model, out _))
                return $"type \"{station.Model}\" is not a model Bluetooth reads ({models}): {cloud}";
            if (NonEmpty(station.Address) is { } mac && !BleAddress.TryParse(mac, out _))
                return $"mac \"{mac}\" is not a Bluetooth address (AA:BB:CC:DD:EE:FF)";
            return null;
        }
    }

    /// <summary>The keys of the Python reader an old config.json may still carry, named for the start log; null when none.</summary>
    [JsonIgnore]
    public string? IgnoredKeysNote
    {
        get
        {
            var keys = new List<string>(2);
            if (BleBackend is not null) keys.Add("bleBackend");
            if (ReaderPath is not null) keys.Add("readerPath (or --reader)");
            return keys.Count == 0 ? null : $"{string.Join(", ", keys)} ignored: since 1.1.0 the built-in Bluetooth reader is the only one (no Python)";
        }
    }

    /// <summary>Why the service cannot poll; null when it can.</summary>
    [JsonIgnore]
    public string? MacProblem => NonEmpty(Station.Address) is null ? "mac is not set: find the station on the page, or put its Bluetooth address into config.json (\"mac\")" : null;

    /// <summary>No station named anywhere: no station.json, no <c>mac</c> and no <c>type</c> in config.json (a first run).</summary>
    [JsonIgnore]
    public bool StationUnset => _pageStation is null && NonEmpty(Mac) is null && !TypeSet;

    private static string? NonEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    [JsonIgnore]
    public string CloudTokenFile => CloudTokenPath ?? Path.Combine(DataDir, "cloud-token.json");

    /// <summary>The cloud may be called: never under the bluetooth source, always under the cloud source, under auto as <see cref="CloudEnabled"/> says.</summary>
    [JsonIgnore]
    public bool CloudOn => _pageEnabled is { } on ? on.Contains(SourceModule.CloudId) : LegacySource switch
    {
        BluettiWatcher.ReadingSource.Bluetooth => false,
        BluettiWatcher.ReadingSource.Cloud => true,
        _ => CloudEnabled ?? File.Exists(CloudTokenFile),
    };

    /// <summary>The cloud history back-fill (design.md §4a): with the cloud allowed by the source and its token file present, unless <see cref="CloudHistory"/> is false.</summary>
    [JsonIgnore]
    public bool CloudHistoryOn => CloudHistory != false && CloudOn && File.Exists(CloudTokenFile);

    /// <summary>The power modes engine (design.md, Power modes): <c>modes.engine</c> = v2 (default) or legacy.</summary>
    public BluettiWatcher.Modes.ModesConfig Modes { get; set => field = value ?? new(); } = new();

    /// <summary>The DTEK Watcher module (design.md §11 DTEK module); off until an address is given.</summary>
    public DtekConfig DtekWatcher { get; set => field = value ?? new DtekConfig(); } = new();

    /// <summary>The most one interval between accepted readings adds to the rebase confirmation: twice the poll interval.</summary>
    [JsonIgnore]
    public int ConfirmStepCapSec => 2 * Math.Max(PollSec, FastPollSec);

    /// <summary>Defaults, then <c>--config</c> (or <c>config.json</c> in the data directory), then the flags.</summary>
    public static StationConfig Load(string[] args)
    {
        var flags = ParseArgs(args);
        string? dataDir = flags.GetValueOrDefault("data-dir");
        string file = flags.GetValueOrDefault("config") ?? Path.Combine(dataDir ?? new StationConfig().DataDir, "config.json");
        var cfg = File.Exists(file)
            ? JsonSerializer.Deserialize(File.ReadAllText(file), StationJson.Default.StationConfig) ?? new StationConfig()
            : new StationConfig();
        if (dataDir is not null) cfg.DataDir = dataDir;
        if (flags.TryGetValue("port", out var port)) cfg.Port = int.Parse(port, CultureInfo.InvariantCulture);
        if (flags.TryGetValue("reader", out var reader)) cfg.ReaderPath = reader;   // the Python reader's flag: accepted, ignored, logged
        if (flags.TryGetValue("flag", out var flag)) cfg.PowerMode.FlagPath = flag;
        if (flags.TryGetValue("power-mode", out var pm)) cfg.PowerMode.Script = pm;
        if (flags.ContainsKey("dry-run")) cfg.DryRun = true;
        if (flags.ContainsKey("no-tray")) cfg.Tray = false;
        cfg.CheckIntervals();
        return cfg;
    }

    /// <summary>How many poll intervals a gap may span before the decision starts over: one missed reading and the read's own time.</summary>
    internal const int GapIntervals = 3;

    /// <summary>
    /// An interval under one second spins the loop: refused at start, as a bad flag is. A gap over maxGapSec starts the
    /// decision over (cut, levels, timers), so with no room for a missed reading a cut never begins: a maxGapSec that short
    /// is raised to fit and named on /api/health. Refusing it would stop the service, and with it every protection.
    /// </summary>
    private void CheckIntervals()
    {
        if (PollSec < 1) throw new ArgumentException($"pollSec must be at least 1 second (it is {PollSec})");
        if (FastPollSec < 1) throw new ArgumentException($"fastPollSec must be at least 1 second (it is {FastPollSec})");
        int least = GapIntervals * Math.Max(PollSec, FastPollSec);
        if (MaxGapSec >= least) return;
        IntervalProblem = $"maxGapSec {MaxGapSec} is under {GapIntervals} x the longer of pollSec and fastPollSec: {least} is used, "
            + "so a missed reading does not start the decision over; set maxGapSec to at least that";
        MaxGapSec = least;
    }

    private static readonly HashSet<string> SwitchFlags = new(["dry-run", "no-tray", "cloud-login", "version", "help"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ValueFlags = new(["config", "data-dir", "port", "reader", "flag", "power-mode"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Flags to values; a switch maps to "1". An unknown flag, a stray word or a value that is itself a flag is refused.</summary>
    internal static Dictionary<string, string> ParseArgs(string[] args) => ParseArgs(args, SwitchFlags, ValueFlags);

    /// <summary>The same for a command with flags of its own, named without their dashes.</summary>
    internal static Dictionary<string, string> ParseArgs(string[] args, IReadOnlySet<string> switchFlags, IReadOnlySet<string> valueFlags)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int i = 0;
        while (i < args.Length)
        {
            string arg = args[i++];
            if (arg is "-h" or "/?") { d["help"] = "1"; continue; }
            if (!arg.StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"unknown argument '{arg}'");
            string key = arg[2..];
            if (switchFlags.Contains(key)) { d[key] = "1"; continue; }
            if (!valueFlags.Contains(key)) throw new ArgumentException($"unknown flag '{arg}'");
            if (i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"--{key} needs a value");
            d[key] = args[i++];
        }
        return d;
    }
}
