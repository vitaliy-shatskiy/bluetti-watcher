# Feature map

The product as a user sees it: what exists, how a user reaches it, and what proves it works. Use it to pick what to check after a change.
The change that adds, renames or alters a feature updates its row in the same commit; a row whose proof no longer exists is a finding.
Test paths are under `tests/BluettiWatcher.Tests/`; `no automated proof` means only the observable named in the row checks it.

The service only reads the station (Bluetooth LE Modbus reads) and the BLUETTI cloud; no row here writes to either.

## Dashboard (`http://127.0.0.1:18940/`, source `src/BluettiWatcher/Web/station.html`)

Every visible text comes from the page's `I18N` table (EN and UK); the names below are the English ones.

| Feature | How a user reaches it | What proves it works | Notes |
|---|---|---|---|
| Page layout (cards, tiles, charts) | Open the `Bluetti Watcher` shortcut or the address | `PageStructureTests.cs`, `PageScriptTests.cs`, `PageSeparatorTests.cs` | No automated proof of the narrow render |
| Language (English by default, Ukrainian) | `Language` list on the `Settings` card | `PageI18nTests.cs` (`The_language_is_English_until_another_is_picked_in_Settings`, every key in both languages) | Reload keeps the choice |
| Setup card: `Find by Bluetooth`, `Pick from my BLUETTI account` | First card while nothing can read a station, or `Change station` | `PageSetupTests.cs`, `PageSetupCloudTests.cs`, `PageStationSetupTests.cs`, `PageSetupCloseTests.cs` | Closes on the first reading after the save; none in two minutes: says what to check |
| Battery ring and header chips (mains, `Every source off`, no reading, test mode, service down) | Open the page | `PageHonestHeaderTests.cs`, `PageNoStationTests.cs`, `PageDryRunNoReadingTests.cs`, `PageDownSourcesOffTests.cs`, `PageChargingTests.cs` | No reading in 26 hours: ring and live tiles hidden; "charging" only while the battery takes power |
| Mode switch: `Auto`, `Normal`, `Eco`, `Max`, own modes | Header, `Power` group | `PageModesHeaderTests.cs`, `PageModeButtonsTests.cs`, `ModeFeedbackApiTests.cs` | Over four choices (three on a phone): `More modes`; `legacy` engine: Auto / Eco / Max |
| `After eco` plan (`Balanced`, `High`, `As before`) | Header, `legacy` engine only | `ReturnPlanApiTests.cs`, `PageModeButtonsTests.cs` | A GUID set by hand shows `After eco: a plan set by hand` |
| Eco countdown | Mains off, before eco begins | `EcoCountdownTests.cs` (`The_page_counts_down_to_eco_at`) | Null on mains, while silent, once eco is on |
| Tiles `Load now`, `Time left`, `This power cut` / `Last power cut`, `Reaches`, `Output`, `Today` | Open the page | `RuntimeEstimatorTests.cs`, `ApiTests.cs` (`Now_has_hours_left_on_battery_and_null_on_mains`); on mains `PageChargingTests.cs`; `Time left` and `Reaches` day and minutes `PageTimeLeftTests.cs`; other tile text: no automated proof | On mains `Time left` has no estimate; range P10-P90 only with enough history |
| `Outage schedule` card: banner, 24-hour grid of the plan and of what happened, emergency outages and a stale schedule with no promise of return, link to the distributor, `Details`, check now | Module on (`dtekWatcher.enabled` or a saved address) | `PageDtekBannerTests.cs`, `PageCompactOutageTests.cs`, `PageForecastTests.cs`, `PageScheduleNotesTests.cs`, `PageOutageSettingsTests.cs` | Hidden when off; a schedule without your queue says so; the grid stays with no plan, the times as text are under `Details` |
| `Battery and load` chart, 1 h to 30 d, planned outages as bands | Range buttons on the card; arrow keys or a tap | `PageHistoryOrderTests.cs`, `PagePlannedOutageTests.cs`, `PageReachableFactsTests.cs`, `PageChartAltKeyTests.cs` | Gaps show `no data`; opens on a range holding the last reading |
| `Battery, last N days` | Card under the chart | `PageHistoryWithoutReadingTests.cs` (`Render_ThirtyDayCard_FilledFromTheHistoryAndHiddenWithNone`) | Up to 30 days of stored history |
| `Energy per hour`; `Load, selected range` (load, what switches on) | Cards under the chart | `PageHoursUnitTests.cs`, `PageLoadCardTests.cs` | Follow the chart range |
| `Power cuts` table, `Show all` | Card under the chart | `PageCutsAllTests.cs`, `PageNumberCardsTests.cs` | No measured end: `readings stopped`, `at least` |
| `Settings`: hibernate (the row names its level) | Settings card switch (v2 engine) | `PageHibernateLevelTests.cs`, `PageModesPanelTests.cs` (`The_hibernate_toggle_puts_the_setting_and_a_refused_change_springs_back`) | Refused change springs back |
| `Settings`: `Notifications`, `Set up`, `Test notification` | Settings card | `PageModesPanelTests.cs` (`The_notifications_switch_turns_all_off_with_one_put_and_the_groups_show_only_when_on_and_opened`), `TrayNotificationTests.cs` | No tray icon: `Not sent: ...` |
| `Settings`: `Battery capacity` | Settings card, `More settings` | `CapacityTests.cs`, `CapacityApiTests.cs`, `PageCapacitySettingsTests.cs` | Empty clears `capacity.json` and falls back to `config.json` or the station model; unknown hides Wh and cycles |
| `Settings`: `Outage schedule address` | Settings card, `More settings` | `PageOutageSettingsTests.cs`, `OutageScheduleApiTests.cs` | Shown with the module off; empty returns to `config.json` |
| `Settings`: version, `Update`, `What's new`, `Automatic updates`, `Update the helper`; the header's `Version ... is out` | Settings card; the button while a newer release is out | `PageUpdateTests.cs`, `Update/UpdateServiceTests.cs`, `Update/BrokerRefreshTests.cs` | Automatic is off at first; a refusal or failure says why; no update without the mains |
| `Reading source`: one switch per source, `Change station`, `Back to the default source` | Reading source card | `PageSourceSwitchTests.cs`, `SourceSwitchApiTests.cs`, `PageNoStationTests.cs` | Each row says what keeps it from reading |
| `Sign in to BLUETTI cloud` / `Sign out` | Reading source card buttons | `ReadingSourceTests.cs`, `CloudLoginTests.cs`, `PageSignOutTests.cs` | No token text ever shown |
| `Last readings` table | Expand the card | `PageNumberCardsTests.cs` (`LastReadings_None_SaysSo`); rows: no automated proof | |
| `Station's own values` (pack, station time to empty, warnings and faults, temperatures) | Card, V2 stations only | `StationExtrasTests.cs` | Hidden for V1 stations or when the station reports none |
| `Power modes` panel: mode list, plain-words summary, failures | Expand `Power modes` (v2 engine) | `PageModesPanelTests.cs` (`Only_what_failed_is_said_as_one_line_with_what_to_do`), `PageRefusalWordsTests.cs` | Hidden under the `legacy` engine |
| `New mode`, mode editor, `Add action`, `Delete` | Power modes panel | `PageModesPanelTests.cs`, `PageModesEditorTableTests.cs`, `PageEditorFocusTests.cs`, `PageEditorGoneTests.cs` | Built-ins not deletable; broker policy warning with a `Copy` command |
| Auto rules (condition, mode, order) | Power modes panel, `More rules` | `PageModesPanelTests.cs`, `PageRulesFocusTests.cs`, `Modes/ModeSelectorTests.cs` | Emptied value refused before send |

## HTTP API (`127.0.0.1:18940`, contract `docs/api.md`)

| Feature | How a user reaches it | What proves it works | Notes |
|---|---|---|---|
| Host and write guards | Any request; writes need `X-Station: 1` | `ApiTests.cs` (foreign Host, Origin, missing header), `SetupApiGuardTests.cs` | 403 with the reason; no CORS header |
| `GET /`, `/index.html` | Browser | `HttpCompressionTests.cs` (compressed, ETag, 304) | |
| `GET /api/now` (`?settle=1`) | `Invoke-RestMethod http://127.0.0.1:18940/api/now` | `ApiTests.cs`, `ModeFeedbackApiTests.cs` | `last` null before a reading |
| `GET /api/history`, `GET /api/events` | `?from=&to=&step=` | `ApiTests.cs` (`History_and_events_keep_only_the_from_to_window`, out-of-range 400) | 400 on unreadable times |
| `GET /api/health` | `Invoke-RestMethod .../api/health` | `StateActionsTests.cs` (`Without_a_mac_health_names_the_problem_and_the_page_is_served`), `NoStationModeTests.cs`, `NativeBleTailTests.cs`, `Modes/BrokerVersionTests.cs` | `sources`: `on`, `off`, `setup` |
| `POST /api/mode` | Body `{"mode":"auto\|eco\|max"}` | `ApiTests.cs` (`PostMode_DuringAnEmergency_Answers409WithTheRefusalCode`), `Modes/ModesApiTests.cs` (`LegacyMode_OnV2_SelectsTheBuiltIn`) | 409 during a battery emergency |
| `GET`, `POST /api/return-plan` | Body `{"returnPlan":"high\|balanced\|previous"}` | `ReturnPlanApiTests.cs` | 409 when the flag folder is missing |
| `GET /api/cloud`, `POST /api/reading-source`, `/api/cloud/sign-in`, `/api/cloud/sign-out` | Page card or REST | `ReadingSourceTests.cs` | 503 while a cloud read holds the reader |
| `GET /api/reading-sources`, `PUT .../{id}` | Page card or REST | `SourceSwitchApiTests.cs`, `SourceModulesTests.cs`, `SetupApiGuardTests.cs` | Every source off is saved too |
| `/api/setup/models`, `scan`, `cloud-devices`, `station` | Setup card or REST | `SetupScanTests.cs`, `SetupCloudDevicesTests.cs`, `SetupStationTests.cs`, `SetupCloudStationTests.cs` | Only a station of the last scan or list is saved |
| `GET`, `PUT /api/settings/capacity` | Settings card or REST | `CapacityApiTests.cs`, `CapacityTests.cs` | Refusals carry a code; `null` clears `capacity.json` |
| `GET`, `PUT /api/settings/outage-schedule`, `POST .../refresh` | Settings card or REST | `OutageScheduleApiTests.cs`, `DtekWatcher/DtekWatcherSourceOverrideTests.cs` | Refusals carry a code |
| `GET`, `PUT /api/settings/notifications`, `POST .../test` | Settings card or REST | `TrayNotificationTests.cs` (api read, switch, test route, bad bodies) | 503 on test without a tray icon |
| `GET`, `PUT /api/update`, `POST .../install`, `POST .../broker` | Settings card or REST | `Update/UpdateApiTests.cs` | 202 at once; a refusal is 409 with a code |
| `/api/modes` CRUD, `/rules`, `/select`, `/catalogue`, `/journal`, `PUT /api/settings/hibernate` | Power modes panel or REST | `Modes/ModesApiTests.cs`, `Modes/ModesTransitionTests.cs` (202 on a long transition) | Every route 409 under `legacy` |

## Installer

| Feature | How a user reaches it | What proves it works | Notes |
|---|---|---|---|
| Setup: install, update, uninstall in windows | `bluetti-watcher-<version>-setup.exe`; Settings > Apps | `tools/test-setup.ps1` (CI, a real installation), `tools/test-setup-script.ps1`, `Install/SetupCommandLineTests.cs` (a sentence for every code) | English or Ukrainian, per user, no elevation; a last step that failed is named on the last page |
| Dry run | `BluettiWatcher.exe --install --dry-run` | `Install/InstallerTests.cs` | Exit 0 nothing in the way, 1 blocked, 5 a newer version is installed |
| Install or upgrade (stage, shortcuts, swap, logon task, health wait) | `BluettiWatcher.exe --install` | `Install/InstallerTests.cs`, `Install/BinarySwapTests.cs`, `Install/InstallCutTests.cs` (a power loss at every step), `Install/InstallWholeTests.cs` | Failed health check puts `bin.old` back |
| First config | No `config.json` yet | `Install/InstallerTests.cs`; `-Mac`, `-CapacityWh`: `tools/test-install.ps1` | An existing config is never changed |
| Shortcuts with the app id (toasts) | The installation | `Install/AppShortcutsTests.cs`, `Install/WindowsShortcutsTests.cs`, `NoticeSenderTests.cs` | No shortcut: tray balloons instead of toasts |
| Wake task | The installation; removed with `--uninstall --wake-only` | `Install/WakeTaskTests.cs`, `Install/TaskAccessTests.cs`, `Install/WakeTaskRealSchedulerTests.cs` | Registered disabled |
| Uninstall | Settings > Apps, or `BluettiWatcher.exe --uninstall` | `Install/UninstallerTests.cs`, `Install/UninstallModesTests.cs`, `Install/UninstallWindowsTests.cs`, `tools/test-setup-script.ps1` | Settings and history stay unless `--delete-data`; Settings > Apps runs the copy of the exe beside the uninstaller, so a damaged installation goes too |
| Unattended update and its repair after a power loss | The page's `Update`, or the automatic switch | `Update/UpdateSupervisorTests.cs`, `Update/UpdateCutTests.cs`, `Update/UpdateHandOverTests.cs` (from 2.2.0) | Output in `update.log`; the temporary task `BluettiWatcherUpdate` removes itself |
| `install.ps1` | `pwsh -NoProfile -File install.ps1 -Apply` | `tools/test-install.ps1` | Passes its switches to the exe; a checkout is published first |
| Admin broker | `install.ps1 -Broker -Apply`, elevated | `tools/test-install.ps1` (broker checks), `Modes/BrokerAdminLocationTests.cs` | Not elevated: service only, the elevated step named |

## Command line (`BluettiWatcher.exe`)

| Feature | How a user reaches it | What proves it works | Notes |
|---|---|---|---|
| `--help`, `--version`, argument errors | `BluettiWatcher.exe --help` | `CliTests.cs` | Unknown flag exits 2 |
| Test mode (`--dry-run`) | Flag or `"dryRun": true` | `StationDryRunTests.cs`, `Modes/ModesDryRunTests.cs`, `Modes/ModesDryRunLeavesNothingTests.cs` | Runs nothing; leaves nothing a later real run acts on |
| `--cloud-login` | `BluettiWatcher.exe --cloud-login` | `CloudLoginTests.cs`, `CliTests.cs` (login lines) | Exit 1 on a failed login |
| `power-mode status\|on\|off\|eco` | `BluettiWatcher.exe power-mode status` | `PowerMode/PmBasicTests.cs`, `PowerMode/PmEcoTests.cs`, `PowerModeGoldenTests.cs` | Corrupt flag exits 2 |
| `power-mode eco` and `off` through the service (v2) | The same commands while the service runs | `Modes/ManualEcoServiceTests.cs`, `Modes/ManualEcoEngineTests.cs`, `Modes/ServiceCommandsWiringTests.cs`, `Modes/ManualEcoTimerTests.cs`; the flag from `config.json`: `PowerMode/PmConfigJsonFlagTests.cs` | Emergency, clock and save failures: `Modes/ManualEcoEmergencyTests.cs`, `Modes/ManualEcoEdgeTests.cs`. Service down: direct; taken over at its start (`Modes/ManualEcoAdoptionTests.cs`, `Modes/ManualEcoCounterexampleTests.cs`) |
| `hook` (Claude Code) | Claude Code hook entry | `HookPowerModeTests.cs`, `HookCompatTests.cs`; the flag from `config.json`: `HookConfigFlagTests.cs` | Normal flag: no output |
| `--broker-allow service\|task\|profile\|inspector <name>` | Elevated shell | `Modes/ModesBrokerPolicyTests.cs` | Needs elevation |
| `--broker-update` | The page's `Update the helper` | `Modes/BrokerUpdateTests.cs`, `CliTests.cs` | Elevated, from the broker's own exe only; exit 1 refused, nothing changed |
| Single instance | Start a second copy | `InstanceLockTests.cs` | Exit 2 past `lockWaitSec` |

## Tray icon and notifications

| Feature | How a user reaches it | What proves it works | Notes |
|---|---|---|---|
| Icon (charge digits over a bar) and tooltip | Notification area | `TrayViewTests.cs` | Green on mains, amber on battery, grey with no fresh reading |
| Menu: Auto, every mode, `Open panel`, `Exit tray` | Click the icon | `TrayMenuTests.cs`, `TrayModesV2Tests.cs` | Exit tray hides the icon until the service restarts |
| Notifications per group (mains, mode changes, low battery, failures, faults, overheating, program updates) | Events in a cut; switches on the Settings card or `notifications.json` | `TrayNotificationTests.cs`, `NoticeSenderTests.cs` | A mode the user picks shows none; `"tray": false` or `--no-tray` means none |

## Background behaviours

| Feature | How a user reaches it | What proves it works | Notes |
|---|---|---|---|
| Eco on mains lost (default 3 min) | Mains off past `mainsLostSec` | `Modes/ModesServiceTests.cs` (`Poll_MainsOffPastMainsLostSec_EntersEcoWithoutTheSwitchEco`), `EcoCountdownTests.cs` | A rejected reading neither advances nor resets the timer (`DecisionSpecTests.cs`) |
| Back to Normal on mains back, changes undone | Mains on past `mainsBackSec` | `Modes/ModesServiceTests.cs`, `Modes/ModeReconcilerTests.cs` (`Reconcile_EcoThenNormal_RestoresPlanGpuAndService`) | A setting changed by hand stays; closed apps stay closed |
| A mode picked by hand held until Auto | Header or tray | `Modes/ModeSelectorTests.cs`; `legacy`: `ServiceAndStorageTests.cs`, `RebaseAndChoiceTests.cs` | `legacy`: until mains changes |
| Battery levels: emergency 20 %, stop 10 %, warning 7 %, hibernate 5 % | Battery falls in a cut | `DecisionSpecTests.cs`, `DecisionLevelTests.cs`, `GuardAndIoTests.cs` | Two agreeing readings; implausible jumps rejected; levels raised at high drain |
| Hibernation after a fresh agreeing reading | Battery at `hibernateAt` in a cut | `GuardAndIoTests.cs`, `ServiceAndStorageTests.cs` (`Hibernate_runs_after_a_fresh_reading_agrees_and_counts_as_fired`) | Refused on mains, unknown grid, incomplete reading |
| Hibernation off: `autoHibernate` and the `no-hibernate` file | Settings card switch; legacy: empty `no-hibernate` in `%LOCALAPPDATA%\bluetti-watcher` | `Modes/ModesServiceTests.cs` (`Start_LegacyNoHibernateFile_CarriedIntoTheSettingAndRenamed`), `ServiceAndStorageTests.cs` (`Kill_switch_file_stops_hibernate`) | v2 renames the file to `no-hibernate.migrated` at start |
| Flag file `%ProgramData%\BluettiWatcher\power-mode.json` | Read by other programs | `GuardAndIoTests.cs` (write backoff, mutex), `PowerMode/PmBasicTests.cs` | Missing file reads `normal` |
| Mode actions (plan, CPU, display, GPU, services, tasks, apps, Phone Link, command pair, RGB) | A mode entered | `Modes/*ModuleTests.cs`, `Modes/PowerModulesTests.cs` | Unavailable here: `unsupported`; admin actions need the broker |
| Reading sources, every source off included | Page switches or `readingSource` in config | `SourceModulesTests.cs`, `NoStationModeTests.cs`, `ReadingSourceTests.cs` (`Fallback_CloudOnly_NeverOpensBluetooth`) | Page choice wins over config; all off: nothing polled, no automatic eco or hibernation |
| Cloud fallback and history gap fill | Bluetooth misses with a token | `CloudReaderTests.cs`, `CloudHistoryTests.cs` | At most 40 history reads a day |
| Encrypted or stalled Bluetooth | A station opening an encrypted handshake | `NativeBleTailTests.cs` | Not retried until restart; cloud answers |
| A cut open releases the station | An open hangs past its cap | `BleHandlesTests.cs`, `BleHeldLinkTests.cs`, `NativeBleRetryTests.cs` | Nothing of the station held after the cut; a link Windows still reports Connected is logged once |
| Outage schedule (two formats) and the `cutWithin` rule | Module on | `DtekWatcher/*Tests.cs`, `Modes/ModesServiceTests.cs` (`Poll_CutWithinRuleAndANearCut_EntersEcoOnMains`, `CutAhead_RunningWindowWithMainsOn_IsDueUnlessMainsCameBackInsideIt`) | Never influences battery levels or hibernation |
| Wake during a cut | `wakeEveryMinutes` > 0 | `WakeTests.cs` | Never armed at or under the floor |
| First run: no station named | No `mac`, no `station.json` | `FirstRunCloudTests.cs`, `StateActionsTests.cs` | Nothing polled without a cloud sign-in; page and API served |
| Station alarms, over-temperature, grid voltage high | Station codes or readings cross a limit | `StationExtrasTests.cs`, `GridVoltageTests.cs` | One event per crossing, rearms below |
| Daily look for a newer signed release | `updateCheck` (on by default) | `Update/UpdateFeedTests.cs`, `Update/UpdatePolicyTests.cs`, `Update/ReleaseSignatureTests.cs`, `Update/UpdatePackageTests.cs` | Told once per version; off or in a dry run: no request |
| Working-set trim | `trimWorkingSet` (on by default) | `MemoryLeverTests.cs` | Task Manager memory small after each poll |
