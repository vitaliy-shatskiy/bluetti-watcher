namespace BluettiWatcher;

/// <summary>
/// Every code the service sends the page in place of prose. The page's dictionary holds, in each language, <c>n_</c> + a note
/// code, <c>v_</c> + a value code, <c>om_</c> + an output mode, <c>st_</c> + an action state and <c>ck_</c> + a rule kind,
/// hyphens as underscores (a test checks).
/// </summary>
internal static class PageCodes
{
    // /api/now notes
    public const string StationSilent = "station-silent";
    public const string HibernateHeld = "hibernate-held";
    public const string MaxHeld = "max-held";
    public const string ReadingRejected = "reading-rejected";
    public const string ReadingRejectedIncomplete = "reading-rejected-incomplete";
    public const string ReadingRejectedImplausible = "reading-rejected-implausible";
    public const string WakeDisarmFailed = "wake-disarm-failed";
    // modeError and the POST's answer
    public const string EcoHeld = "eco-held";
    public const string AutoHeld = "auto-held";
    public const string FlagUnreadable = "flag-unreadable";
    public const string ModeDroppedBack = "mode-dropped-back";
    public const string ModeDroppedLost = "mode-dropped-lost";
    public const string ModeDropped = "mode-dropped";
    public const string ModeFailed = "mode-failed";
    public const string ModeOther = "mode-other";
    // modeHold: what holds the mode under the buttons, and until when
    public const string MaxPinnedCut = "max-pinned-cut";
    public const string MaxPinnedMains = "max-pinned-mains";
    public const string EcoPinnedCut = "eco-pinned-cut";
    public const string EcoPinnedMains = "eco-pinned-mains";
    public const string AutoNext = "auto-next";
    // the eco chip
    public const string EcoEmergency = "eco-emergency";
    public const string EcoEmergencyOver = "eco-emergency-over";
    public const string EcoMains = "eco-mains";
    public const string EcoUntil = "eco-until";
    // DTEK Watcher notes
    public const string DtekQueuesUnknown = "dtek-queues-unknown";
    public const string DtekNoSchedule = "dtek-no-schedule";
    public const string DtekStale = "dtek-stale";
    public const string DtekQueueNotFixed = "dtek-queue-not-fixed";
    public const string DtekGroupRefuted = "dtek-group-refuted";
    public const string DtekGroupNotHouse = "dtek-group-not-house";
    public const string DtekUpdateUnreadable = "dtek-update-unreadable";
    public const string DtekDatasetFailed = "dtek-dataset-failed";
    public const string DtekDatasetStale = "dtek-dataset-stale";
    public const string DtekSiteBlocked = "dtek-site-blocked";
    public const string DtekSiteFailed = "dtek-site-failed";
    public const string DtekConfig = "dtek-config";
    public const string DtekNotStarted = "dtek-not-started";
    public const string DtekModuleError = "dtek-module-error";

    // PUT /api/settings/outage-schedule refusals (design.md §11 rule 31). No notes: the page's dictionary holds err_ + the
    // code, so they stay out of the public note constants the note list must equal.
    internal const string OutageUrlHttps = "outage-url-https";
    internal const string OutageUrlHost = "outage-url-host";
    internal const string OutageUrlLong = "outage-url-long";
    internal const string OutageUrlSave = "outage-url-save";
    /// <summary>A body that is not <c>{ "url": string }</c>: only a client other than the page sends one.</summary>
    internal const string OutageUrlBody = "outage-url-body";

    /// <summary>The refusal codes the page translates as <c>err_</c> + the code, hyphens as underscores.</summary>
    public static IReadOnlyList<string> OutageUrlRefusals { get; } = [OutageUrlHttps, OutageUrlHost, OutageUrlLong, OutageUrlSave];

    // The reading-source switches and the first-run setup (docs/api.md): 400 refusals, err_ + the code on the page.
    internal const string SourceUnknown = "source-unknown";
    internal const string StationAddress = "station-address";
    internal const string StationNotScanned = "station-not-scanned";
    internal const string StationModel = "station-model";
    /// <summary>A cloud pick (no address) whose model the last cloud device list did not hold, or sent before any list.</summary>
    internal const string StationNotListed = "station-not-listed";
    internal const string SetupBody = "setup-body";
    /// <summary>A save that could not be written (500); the page shows it as err_ + the code.</summary>
    internal const string SetupSave = "setup-save";

    /// <summary>The setup and switch refusal codes the page translates as <c>err_</c> + the code.</summary>
    public static IReadOnlyList<string> SetupRefusals { get; } = [SourceUnknown, StationAddress, StationNotScanned, StationModel, StationNotListed, SetupBody, SetupSave];

    // Why a switched-on source cannot poll (GET /api/reading-sources problem.code); "signed-out" is a value code above.
    internal const string SourceNoStation = "no-station";
    /// <summary>A Power modes action that cannot run because none of its commands is set up (GET /api/modes action code).</summary>
    internal const string ModeNoCommands = "no-commands";
    /// <summary>A station is chosen (a cloud pick, or a type with no mac) but Bluetooth has no address for it.</summary>
    internal const string SourceNoAddress = "no-address";
    internal const string SourceNotReadable = "not-readable";
    /// <summary>A first run (no station named) whose cloud account holds no device of the model looked for.</summary>
    internal const string SourceNoDevice = "no-device";

    /// <summary>Every note code above (no reflection: the service is NativeAOT; a test compares it with the constants).</summary>
    public static IReadOnlyList<string> Notes { get; } =
    [
        StationSilent, HibernateHeld, MaxHeld, ReadingRejected, ReadingRejectedIncomplete, ReadingRejectedImplausible, WakeDisarmFailed, EcoHeld, AutoHeld, FlagUnreadable, ModeDroppedBack, ModeDroppedLost, ModeDropped,
        ModeFailed, ModeOther, MaxPinnedCut, MaxPinnedMains, EcoPinnedCut, EcoPinnedMains, AutoNext, EcoEmergency, EcoEmergencyOver, EcoMains, EcoUntil, DtekQueuesUnknown, DtekNoSchedule, DtekStale, DtekQueueNotFixed,
        DtekGroupRefuted, DtekGroupNotHouse, DtekUpdateUnreadable, DtekDatasetFailed, DtekDatasetStale, DtekSiteBlocked, DtekSiteFailed, DtekConfig, DtekNotStarted,
        DtekModuleError,
    ];

    /// <summary>
    /// Codes sent as values: DTEK states and sources, source states, read error classes, the page's modes, "battery lasts",
    /// the reading sources, the cloud's states and the sign-in's (GET /api/cloud), the fields a rejected reading lacked.
    /// </summary>
    public static IReadOnlyList<string> Values { get; } =
        ["off", "ok", "stale", "none", "blocked", "failed", "network", "format", "dataset", "site", "auto", "eco", "max", "yes", "no", "unknown",
         "bluetooth", "cloud", "signed-out", "sign-in-needed", "error", "idle", "waiting", "signed-in",
         "soc", "ac-input-power", "ac-output-power", "output-mode"];

    /// <summary>The station's output modes (bluetti_bt_lib enums/output_mode.py), CLOUD_MAINS (a cloud reading with AC input, design.md §4 AC2a) and BLE_MAINS (the same from a Bluetooth model with no output-mode field).</summary>
    public static IReadOnlyList<string> OutputModes { get; } = ["STOP", "INVERTER_OUTPUT", "BYPASS_OUTPUT_C", "BYPASS_OUTPUT_D", "LOAD_MATCHING", "CLOUD_MAINS", "BLE_MAINS"];

    /// <summary>The modes engine's action states as /api/modes sends them (<c>ActionStatus</c>; a test compares the enum).</summary>
    public static IReadOnlyList<string> ActionStatuses { get; } = ["unknown", "satisfied", "applied", "failed", "unsupported", "relinquished", "restore-failed"];

    /// <summary>The Auto rule kinds as /api/modes sends them (<c>ConditionKind</c>; a test compares the enum).</summary>
    public static IReadOnlyList<string> ConditionKinds { get; } = ["mainsOffFor", "mainsOnFor", "socBelow", "cutWithin", "timeWindow"];

    /// <summary>The page's dictionary keys for every code, the setup and switch refusals as <c>err_</c> + the code.</summary>
    public static IEnumerable<string> Keys() =>
        Notes.Select(c => "n_" + c).Concat(Values.Select(c => "v_" + c)).Concat(OutputModes.Select(c => "om_" + c))
            .Concat(ActionStatuses.Select(c => "st_" + c)).Concat(ConditionKinds.Select(c => "ck_" + c)).Concat(SetupRefusals.Select(c => "err_" + c))
            .Select(k => k.Replace('-', '_'));
}
