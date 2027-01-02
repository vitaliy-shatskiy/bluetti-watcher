# Changelog

All notable changes to this project are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses [Semantic Versioning](https://semver.org/).
The release notes on GitHub are this file's section for the tag.

## [Unreleased]

## [2.3.0] - 2027-01-02

### Added

- Setup: download `bluetti-watcher-<version>-setup.exe`, open it, press Install. No terminal and no PowerShell, in English or
  Ukrainian, for your Windows account only.
- Bluetti Watcher is listed in Windows Settings > Apps and is uninstalled there. What a power mode changed is put back first,
  and you choose whether your settings and the history go too. After an update by the button run Setup once to get the entry.
  The uninstall works also when the program's own files are damaged or gone.
- When Setup cannot install, it says why and what to do; an installation that hangs ends by itself after 4 minutes, an uninstall
  after 5. When only a last step failed, the program is installed and the last page names that step.
- `BluettiWatcher.exe --install` and `--uninstall`: the same from a terminal; `--help` lists their options.

### Changed

- PowerShell 7 is no longer needed to install, to run, to wake the PC or to update. The Update button of 2.2.0 itself still
  needs it once; without it, run Setup.
- An older version no longer installs over a newer one unasked: Setup asks first, `--install` wants `--allow-downgrade`.
- `install.ps1` still works and hands the installation to the exe; the admin broker is still set up by it. Without `-Port` it
  keeps the port of the installed version, and when a step of the installation fails it leaves the broker step out.

### Fixed

- The PC is woken during a cut also for a user signed in as Windows' built-in Administrator: the installation took its own wake
  task for a wrong one and removed it.

### Removed

- `tools/swap.ps1`, `tools/wake-task.ps1` and `tools/shortcut.ps1`: the exe does their work.
- The update problem codes `no-pwsh` and `policy-refuses` of `/api/update`.

## [2.2.0] - 2027-01-02

### Added

- The outage card says when the distributor has announced emergency outages and its schedules are not in force
  (`dtekWatcher.emergency`) or may not be (`null`), and links to the distributor's page (`dtekWatcher.siteUrl`).
- Updates from the page: a notification and an Update button in Settings when a newer release is out. The release's
  signature is checked before anything of it runs, and a failed or cut update leaves a working version running. To come
  to this version, run `install.ps1 -Apply` by hand once, from an elevated PowerShell if you use the admin broker.
- Automatic updates, a switch in Settings, off at first: a release installs itself 24 hours after it was signed, with the
  mains on and no planned outage near.
- An "Update the helper" button that refreshes the admin broker's copy behind the Windows administrator prompt.
- A daily request to `github.com` for the latest release, anonymous; `"updateCheck": false` turns it and the updates off.
- The notification group "Program updates" (`updates`), `GET`/`PUT /api/update`, `POST /api/update/install` and
  `/api/update/broker`.

### Changed

- The page's language is picked in Settings (a list, English and Ukrainian) and no longer in the header. The page is in English
  until another language is picked, whatever the browser's language; a choice made earlier stays.
- The power modes stand at the top of the header without the "Power" label; each mode's tooltip says what it does.
- `install.ps1` gives the user full control of the program's own scheduled task `BluettiWatcher`, so the service can update
  itself without elevation. The task runs with the user's own rights, as before.
- Two runs of `install.ps1 -Apply` at once: the second says so, changes nothing and exits 2.
- The outage card shows its 24-hour grid at once, emergency outages and a missing schedule included: the cell is the plan,
  the stripes over it are what really happened, right on clock-change days too. The outage times as text moved under
  Details, which no longer lists sources that work and other technical facts.

### Fixed

- A stale schedule no longer promises when the power will be back or that the battery lasts until then: the card says the
  time is not known and how long the battery lasts.
- "Check now" no longer answers a green "Schedule checked" when the source has nothing newer than the stale schedule.

## [2.1.0] - 2026-12-29

### Added

- Editable battery capacity in `Settings → More settings` (saved to `capacity.json`, 50–100 000 Wh) and
  `GET`/`PUT /api/settings/capacity`.

### Changed

- Known BLUETTI models with built-in batteries automatically use their nominal capacity (for example `EL100V2` 1024 Wh,
  `AC200PL` 2304 Wh). Modular (`AC300`, `AC500`, `EP600`, `EP760`, `EP800`, `EP2000`) and unknown models treat capacity
  as unknown (`null`) instead of assuming 2304 Wh; `/api/now` emits `"capacityWh": null` and the page omits Wh and
  cycle counts while measured `rate` runtime and raised safety levels still run.
- A configured `efficiency` below 0.4 counts as 0.4 and above 1 as 1 in the battery-time formula.
- `install.ps1` comments and dry-run notes describe model-based capacity defaults and page editing instead of 2304 Wh.

### Fixed

- Cached `runtimeEfficiency` and `runtimeModel` now carry `runtimeCapacityWh` and are automatically reset whenever
  capacity or station changes (including across upgrades and restarts; existing cached data with no stamp is taken
  as learned with `capacityWh` of `config.json`, or 2304 Wh when it has none, so a right capacity keeps it). Switching stations also deletes `capacity.json`, and the fitted model's history
  window is clamped to `stationChangedAt`.

## [2.0.10] - 2026-12-28

### Fixed

- The outage card said "stale schedule" whenever the schedule had not changed for 90 minutes, and a refresh could not
  clear it. It now goes by the source's own last check: an unchanged schedule stays current, and one whose source
  stopped checking is still called stale. `/api/now` gives the time as `dtekWatcher.checkedAt`.

## [2.0.9] - 2026-12-28

### Fixed

- Cloud source: live readings from `getDeviceLastAlive` whose fields are populated (such as on `EL100V2`) are no longer
  discarded when the cloud sets `allFieldIsNull` to `true`; empty, stale, and all-zero answers are still rejected.

## [2.0.8] - 2026-12-22

### Changed

- The outage card says each thing once: Details no longer repeats the queue number, the planned outage, its end and the
  two days shown above it. The next planned outage stays there while the banner speaks of another cut.

### Fixed

- The power plan beside the mode buttons could name the previous mode's plan for up to a minute after a
  switch or an edit of the modes or rules.

## [2.0.7] - 2026-12-22

### Fixed

- The Claude Code hook on a PC whose `config.json` names another flag file (`powerMode.flagPath`) read the default flag,
  so sessions were told the wrong power mode. Without `POWER_MODE_FILE` it now reads the flag the service uses.

## [2.0.6] - 2026-12-22

### Fixed

- `power-mode` commands on a PC whose `config.json` names another flag file (`powerMode.flagPath`) read and wrote the
  default flag instead: `status` said normal while the service held eco, and `eco` and `off` did not reach the running
  service but switched the PC themselves. Without `POWER_MODE_FILE` the commands now take the flag the service uses.
- With `powerMode.extraReaders` set, `power-mode status` called the service's flag not valid, `eco` could not confirm
  what the service did, and `off` refused the flag folder. The commands now take the mutex, task prefix and extra
  readers from `config.json` as well; a `POWER_MODE_*` variable that is set still wins.

## [2.0.5] - 2026-12-21

### Changed

- `power-mode eco` under the `v2` engine is a mode selection with an end time: the running service applies it and goes
  back to Auto at that time, in a power cut and across a restart too. The header line says until when.
- `power-mode off` under the `v2` engine ends the eco you started. Eco that the service keeps (a power cut, Eco picked
  on the page) stays, and the command says who keeps it.
- Going back to 2.0.1 while such an eco runs: 2.0.1 does not know its end and holds Eco until Auto is pressed.

### Fixed

- A `power-mode eco` beside the `v2` engine left the GPU limit capped or Power saver active after its end, ended eco
  inside a power cut, or lost its plan to the next poll: two writers kept separate records of what to put back. One
  writer does it now. An eco started while the service is down is taken over when it starts, with its end time and
  what it owes.
- `power-mode eco -Until HH:mm` in the hour the autumn clock change repeats ended an hour or a day late.

## [2.0.4] - 2026-12-21

### Fixed

- Hours filled from the cloud history while the PC was off showed as "no power" although mains was on: a full station
  with nothing plugged in draws nothing from the grid. Such points now read as no data.
- The admin broker installs only the exe the elevated run itself verified (SHA-256): a process of the user can no
  longer swap the copy that runs as SYSTEM. `install.ps1 -Broker -Apply` from a source checkout is refused; run
  `install.ps1 -Apply` elevated there.
- The power-mode tool stand-ins (`POWER_MODE_POWERCFG`, `_SCHTASKS`, `_NVIDIASMI`, `_ELEVATED`) are honoured only
  under `POWER_MODE_TEST=1`, so the user's environment cannot name an exe that runs elevated.
- A failing station.db write (a full disk) no longer stops the poll: eco, emergency and hibernation still come.
- A `maxGapSec` too short for the poll interval meant a power cut was never seen; it is raised to fit and named on
  `/api/health`. An interval under 1 second is refused.
- Cloud source: after hours at 100 % on mains the first readings of a cut were taken for a frozen cloud cache.
- Modes: a module that could not run once stayed off for the whole mode and its changes could be lost; after a reboot
  in Eco the GPU limit and stopped services were left as "changed by hand" instead of applied again.
- `cutWithin` read 0 minutes for the whole planned window after mains came back early.
- Page: the "outage outside the schedule" banner showed for a late planned cut and with no schedule; the time left
  said "tomorrow" for any later day and could read "1 h 60 min".

## [2.0.3] - 2026-12-06

### Fixed

- The page's server could end its stop with an error instead of a clean exit: a pending accept raced the stop and its
  "operation aborted" escaped. The stop is now the one way out of a pending accept.

## [2.0.2] - 2026-12-05

### Fixed

- Bluetooth: a connection that hangs no longer leaves Windows holding a link nobody can use. An open cut at its time
  limit closes the station's device and services at once, inside the service, and keeps its second try; when Windows
  still reports the station connected after repeated hangs, one log line says whether this service holds anything of it.
- The DTEK outage schedule: the default dataset moved to `uapowerguardkit/outage-data-ua` (the old
  `Baskerville42/outage-data-ua` repository is gone and answered 404).
- The DTEK outage schedule: a dataset that stopped updating (every day in it already past) is reported as stale, "the
  dataset stopped updating: its newest day is …", instead of a format error; the last good schedule stays in use.

## [2.0.1] - 2026-11-30

### Fixed

- The page said "charging" on mains with a full battery; it now says so only while the battery takes power, else
  "Grid on" and "on mains".
- Declining the BLUETTI cloud sign-in could leave the browser tab without an answer: the local page stopped before it
  was sent.

## [2.0.0] - 2026-11-30

### Added

- A setup card comes first on the page while nothing can read a station. "Find by Bluetooth" lists the stations nearby,
  "Pick from my BLUETTI account" lists the stations of your account by model (no Bluetooth needed); one click saves the
  one you pick. Each failure says what to do, and a saved station with no reading after two minutes says what to check.
  "Change station" on the Reading source card opens the card again.
- Reading source card: one switch per source (Bluetooth, BLUETTI cloud) with its state and what keeps it from reading,
  in place of the Auto, Bluetooth and Cloud buttons. With every source off the service runs without a station:
  automatic eco and hibernate do not act, and the page says so.
- Outage schedule: the planned outages of the last 30 days as striped bands on the battery chart; during a cut, the
  charge expected when mains returns ("The battery lasts until 18:00, about 42% left"); today's and tomorrow's outages
  as a list, the 24-hour grid under "Details"; a button that checks the schedule now.
- Outage schedule: its address is set on the Settings card, under "More settings" (an empty field returns to
  `config.json`). A second format is read: a list of days per queue (for example Prykarpattiaoblenergo,
  `https://be-svitlo.oe.if.ua/schedule-by-queue?queue=4.1`). A schedule without your queue says so.
- The charts and the charge ring answer the keyboard and a tap; explanations that were tooltips are text.
- API (docs/api.md): `/api/reading-sources`, `/api/setup/models`, `/api/setup/scan`, `/api/setup/cloud-devices`,
  `/api/setup/station`, `/api/settings/outage-schedule` and its `/refresh`. `/api/health` has `sources` (`on`, `off`,
  `setup`); `dtekWatcher` in `/api/now` has `planned` and `socAtReturn`; `/api/modes` actions may have `code`.
- Files in the data directory: `station.json` (the station picked on the page, wins over `mac` and `type` in
  `config.json`) and `outage-source.json` (the schedule address, wins over `dtekWatcher.datasetUrl` and turns the module
  on). With one deleted, `config.json` applies again.
- Thanks to sPYfromFranik for the ideas in their fork.

### Changed

- `install.ps1` needs no `-Mac` and no `-CapacityWh`: the setup card finds the station, the capacity defaults to 2304 Wh.
  With no `mac` and a cloud sign-in, the cloud alone reads the station.
- The release zip holds only what running and setup need; its links to other documents and images go to GitHub.
- Downgrade to 1.10.6: it does not read the new `reading-source.json` (logged, `config.json` applies) nor a station
  picked on the page: put the station's `mac` and `type` into `config.json` first.
- API: `POST /api/reading-source` saves a choice that leaves nothing to poll instead of refusing it with 409.
  `readingSource` in `/api/health` and `/api/cloud` may be `off`. In `dtekWatcher`, `source` may be `endpoint` and
  `queuesSource` `schedule`.
- Page header: a silent station shows its model, its last reading and for how long it has been silent; a service that
  stops answering greys the live values and says since when; the dry run reads "Test mode, nothing is switched".
- Page: one "Load, selected range" card in place of two; "Show all" in the power cuts table, where a cut with no measured
  end reads "at least"; the chart's legend names the emergency and stop lines; the hibernate row names its level.
- Page wording: the DTEK Watcher card is "Outage schedule", "As in the settings file" is "Back to the default source";
  no configuration keys or service text (a copy icon holds the service's own words); one style for dates and numbers.

### Fixed

- `--dry-run` no longer applies or restores the power modes' actions (power plan, GPU limit, services and the rest): it
  logs what it would do. It leaves nothing a later real run acts on: the modes' settings and journal, the decision
  state, the wake and the events of what it decided are not written. Readings, cloud history, learned values and the
  outage schedule still are.
- Page: with no reading in the last 26 hours the history cards are drawn from the stored history instead of staying
  empty, and the chart opens on a range that holds the last reading.
- Power modes: the mode editor and the Auto rules keep the keyboard, the caret and the typed text when the page refreshes
  or a save is refused; an editor open on a mode deleted on another page stays and says so.
- Power modes: an action with no command set up says so instead of "does not work on this PC".
- Page: "service not answering" under the mode buttons goes once the service answers again.
- Page: the number steppers of Power modes are as tall as their buttons; the energy chart's unit is clear of the bars.
- Page: "Sign out" of the cloud shows only while a token is held.
- Phones: at 320 px the page is no longer wider than the screen, and the mode buttons are not cut.

## [1.10.6] - 2026-11-21

### Changed

- Page: the 1.10.5 page redesign is withdrawn. The page is the 1.10.4 page again (every card, chart, the battery ring
  and the layout), with the text and element fixes below. With it, tray and Windows notifications are in English again,
  and `GET/PUT /api/settings/page` and `page-settings.json` are gone.
- Page texts: no middle dots or text arrows between facts. The header names the mains state in one chip ("On battery",
  "Charging 300 W", "Grid on") and the plan in force by its name; mode and action names come in the page's language,
  day counts with their plural forms, the broker's failure and its next try in local time. The 30-day tiles share one
  baseline.
- Power modes panel: each mode is plain lines worded from its actions with one "Set up" button; the usual Auto pair
  reads as one sentence with the minutes editable ("More rules" opens the full list); only what failed is shown. The
  panel has no mode switch of its own: the header's is the one. The mode editor opens in place.
- Mode editor: the GPU limit is one choice, the card's lowest limit or watts of your own, stepped by 10 within the
  card's range, with the range and the usual limit as a hint; a saved percent shows in watts and is kept until edited.
  Each action block has its title, Remove and an on switch in its header. No browser checkboxes, no asterisks, no list
  of one choice; field names and values in the page's language.
- Page: a Settings card above the reading source holds "Hibernate on low battery", "Notifications" (all on or off;
  "Set up" switches each group) and the test notification. They left the folded Power modes panel.
- Notifications: a mode you pick yourself (the page, the tray, the command line, an edit) shows no notification. Its
  event is `mode-chosen`; a switch the service makes on its own stays `mode-changed`.
- Notifications: `notifications.json` and `/api/settings/notifications` take `enabled`, a switch over every group that
  keeps each group's own value.
- Power modes: a fresh install's Normal sets the Balanced plan, so leaving Eco ends on Balanced even after a hand change
  during Eco. A saved mode is not rewritten.
- API: the action catalogue (`GET /api/modes/catalogue`) is built at start; an ask is answered from the last build at
  once while one rebuild runs behind it. The page asks for it at load, so a mode block paints once, with its lines. A
  GPU's discovery item gives its `min`, `max` and `default` watts as `numbers`.

### Removed

- The `gpu.idleWatcher` action, which only logged what kept an idle GPU at full clock. A saved mode or journal entry of
  it is dropped at start with one log line; the event `gpu-idle-p0` is no longer written.

### Fixed

- Page: the mode editor's "[object Object]" fix of 1.10.5 is kept: a list of objects is edited as rows and saving with
  nothing changed writes the same settings back.
- Page: a mode block no longer shows bare action names for a few seconds before its lines.
## [1.10.5] - 2026-11-21

### Changed

- Page: redesigned after a full design review. One control set (32 px buttons, one segmented look, small tags that do
  not look like buttons), a readable type scale with sentence-case headings, and no middle dots or text arrows between
  facts (a page test fails on any). Sections run header, live tiles, power modes, outage schedule, charts, last 30 days,
  tables, data source; a footer names the version and the last update.
- Page header: the name and the station model on separate lines, one mains tag ("On battery" / "On mains"), and one mode
  switch in the order Auto, Eco, Normal, Max with localized names. Up to five modes show as buttons, more go behind
  "More"; when the buttons do not fit, the whole switch becomes one menu, so a label is never cut. A press moves the
  selection at once, a thin bar marks a change still running, the last press wins, and a refused change says why with
  "Try again".
- Page tiles: battery with a meter, load with the last hour, "Battery lasts until" shown once (smoothed over the last 10
  minutes of load), the current or last outage, output and time off mains today, on shared baselines.
- Page charts: battery and load are two stacked plots on one time axis with outage bands, labelled 20 % and
  hibernation levels, a "Now" line, a dashed forecast and five ranges.
- Page outage schedule: one timeline strip per day with the outage intervals as text, the current one tagged, and a
  "Battery will last" / "Battery will not last" tag.
- Page power modes: always open; a summary of the mode and why, the actions as a list with status words, modes as rows
  edited in place with Save and Cancel, delete with Undo (switching to Auto first when the deleted mode is chosen), Auto
  rules as sentences with minute steppers, and hibernation and test notifications as separate settings rows.
- Page tables and statistics: one fact per column with units in every cell, energy in kWh, plain names for the
  recurring and selected-range load.
- Page data source: collapsed to one line while nothing needs attention, opens by itself on a problem, can be hidden
  (stored by the service in `page-settings.json`, `GET/PUT /api/settings/page`); a cloud sign-in can be cancelled and
  times out after 5 minutes.
- Tray and Windows notifications speak the page's language (the page sends it to the service).

### Fixed

- Page: the mode editor showed "[object Object]" for a setting that is a list of objects (for example Windows services);
  such a list is now edited as rows, and saving with nothing changed writes the same settings back.

## [1.10.4] - 2026-11-20

### Fixed

- Page: under the v2 modes engine an Eco or Max press in the header jumped back to Auto. The header painted the legacy
  engine's state from `/api/now`; it now reads `GET /api/modes`, the same view the Power modes panel reads, and presses
  through the same select. A read sent before a press never paints over it, a change still running when the page opens
  is followed to its end, and a repaint touches only what changed, so the buttons no longer flicker.
- Page: the rows the charts draw are merged in one place, in time order and one per time, so a row that arrives out of
  order can no longer draw a line back across the chart or the load sparkline.
- Page: the Reading source card no longer shows the service's English text, the token file's path or an ISO UTC time. The
  cloud chip's tooltip and the line under the buttons are worded in the page's language (for example "Signed in until
  21.12.2026 21:06", local time); a failed sign-in says one short sentence. Signed in with a token that still runs, the
  Sign in button is hidden.
- API: `GET /api/cloud` and `/api/health` give `cloud.until`, when the access token runs out (null without a readable
  token).

### Changed

- Page: under the v2 engine the header shows Auto and every mode (built-in names in the page's language); modes past the
  fourth go to a menu beside the buttons (past the third on a phone). The line under the buttons says what Auto picked.
  The After eco row belongs to the legacy engine and is hidden under v2. The language toggle has no separator dot.

## [1.10.3] - 2026-11-20

### Fixed

- Bluetooth: a stale Windows GATT cache no longer fails every poll. When the notification subscription (or any step of
  the cached lookup) fails after ff01/ff02 came from the cache, the same open looks them up over the air once, within
  the same cap. A failure names the cache mode of each step, for example
  `the notification subscription (uncached): Unreachable; from the cache: the notification subscription (cached): Unreachable`.

### Changed

- Documentation rewritten: both READMEs (English and Ukrainian), `docs/design.md`, `docs/api.md`,
  `docs/configuration.md`, `docs/bluetti-protocol.md`, `power-mode/README.md`, `CONTRIBUTING.md` and the code comments,
  checked against the code. The uninstall steps now restore the active power mode first and remove the admin broker.

## [1.10.2] - 2026-11-20

### Fixed

- Bluetooth opens that stalled for over 12 s every 7-30 minutes, twice in a row: each poll looked the station's GATT
  services and characteristics up over the air. They now come from Windows' cache first; only when the cache fails or
  holds no ff01/ff02 does the same open look them up over the air, within the same cap. The connection is still closed
  after each poll, so the phone app can connect. The `hung in:` step of a cut open names the cache mode, for example
  `hung in: GATT services (uncached), try 2 (the last answered Unreachable)`.
- No more "Admin broker out of date" notice at every elevated upgrade: the new service started seconds before
  `install.ps1` refreshed the broker. The service now tells a broker still older than itself 10 minutes after its
  start, once per version (`/api/health` names the state all along).
- The first notices after an install are Windows toasts, no longer tray balloons: `install.ps1` writes the shortcuts
  (the Start-menu one carries the notifications' app id) before it starts the new service.

## [1.10.1] - 2026-11-20

### Changed

- Notifications stay in the Windows notification centre after their banner is gone: they are Windows toasts under the
  app id `BluettiWatcher`, which `install.ps1` now sets on the Start-menu shortcut "Bluetti Watcher". A click opens the
  page. Without that shortcut (a run without the installer, or an install before this version until `install.ps1`
  runs again) they stay tray balloons, which Windows keeps nowhere; the log says which (`tray: notices are ...`).
  The exe grows by 29 KB.
- A Bluetooth connection open cut at its cap says which step it hung in, for example
  `the connection did not open within 12 s (hung in: GATT services (connecting))`: a station Windows never connected
  to is told from a GATT setup that stalled after the connection.

### Fixed

- A modes write (`PUT /api/modes/{id}` and every other modes change) answers within its 5 s wait again (202, pending)
  when an action or a module's check blocks its thread: a refresh-rate change blocks while the screens resync, and the
  change ran on the request's own thread, so the 5 s wait never started and the connection was dropped at the server's
  10 s limit. The change now starts on the thread pool, never on its caller's thread.
- The refresh-rate action's form says that a refresh-rate change can crash a browser's GPU process, which then renders
  in software until the browser restarts.

## [1.10.0] - 2026-11-20

### Added

- "Send a test notification" in the modes panel (`POST /api/settings/notifications/test`): one notification whatever
  the switches say, so a missing one points at Windows. Each notification shown is logged (`notice: <group> <title>`).
- Power modes: the action "RGB lighting off (OpenRGB)" (`rgb.lighting`). Entering a mode turns the chosen devices (none
  chosen = all) off through OpenRGB's SDK server; leaving loads the OpenRGB profile you pick, or leaves the lighting off
  when none is picked. It is not a snapshot of what was lit: OpenRGB cannot read some controllers, and its device
  detection resets some (a Gigabyte RGB Fusion 2 board), so your saved profile is the "on" state. When no OpenRGB
  server runs, the action starts one headless (no window, no tray icon) under your user and leaves it running; the
  page, the catalogue and a disabled action never start it. OpenRGB.exe comes from the install folders or config.json
  `modes.openRgbPath`; without it the action is unavailable and says why. The built-in Eco lists it off.

### Fixed

- The mode-change notification comes once the mode's actions ran, not before them: a refresh-rate change blanks the
  screens for seconds while they resync, and the notification, a banner of a few seconds that Windows keeps nowhere
  else, was gone by the time they came back. The `mode-changed` event is stored at the same moment.

## [1.9.0] - 2026-11-20

### Changed

- Bluetti Watcher runs on .NET 11 (SDK 11.0.100, `net11.0-windows10.0.19041.0`), still one NativeAOT exe. Building it
  needs the .NET 11 SDK. Arithmetic is checked: an overflow stops the operation instead of wrapping silently.
- Package updates: Microsoft.Data.Sqlite.Core 10.0.13 -> 11.0.0; SQLitePCLRaw.provider.winsqlite3 2.1.11 -> 3.0.5
  (Microsoft.Data.Sqlite.Core 11 needs SQLitePCLRaw 3; SQLite is still Windows' own `winsqlite3.dll`); tests only:
  Jint 4.17.0 -> 4.18.0, xunit.v3 4.0.2 -> 4.0.3.

### Fixed

- After a sleep or hibernation and a service restart, a mode's runtime writes (a paused backup, a held task) are kept:
  on .NET 11 the awake-time counter skips sleep, so the boot time came out late and those writes were taken for lost
  in a reboot. The boot time now counts the time asleep.
- An action saved through `POST`/`PUT /api/modes` without an `enabled` field is enabled, as documented: the .NET 10
  JSON source generator set every missing init-only field to its type's default (`false`), the .NET 11 one keeps the
  declared default.
- A cloud token file with an absurd lifetime ends at the last representable date or at 1970 instead of failing to
  load, and an empty battery history gives no measured drain instead of an error.

## [1.8.1] - 2026-11-20

### Fixed

- A mode change from the page, the API or the tray runs to its end. A mode whose actions took longer than the
  server's 10 s request limit (a slow command pair) used to stop half-way: some actions applied, the rest not run, the
  page still naming the old mode and the request dropped. A change now runs on the service's own lifetime (only the
  service stopping ends one); a write waits at most 5 s, then answers 202 with `pending` and `switching`, and the
  Power modes panel says "Switching to ..." until the view shows the mode in force.
- A scheduled task the user may not change (an administrator's or SYSTEM's) is changed through the admin broker again:
  the request named the task in a field the broker does not take, so every such change was refused.

### Added

- An entry of a mode the admin broker's policy does not list (a service, a scheduled task, a driver profile) is said
  where you act: saving the mode answers with a warning per entry and the exact elevated `--broker-allow` command, shown
  under the action with a copy button, and while the mode is active the panel's problems name it. The service never
  elevates: you run the command in an elevated PowerShell.

## [1.8.0] - 2026-11-20

### Added

- Power modes are on by default (`modes.engine` = `v2`): Normal, Eco, Max and your own modes, each a list of actions,
  chosen by Auto rules (mains off or on for a while, battery under a level, a planned outage within some minutes from
  the DTEK module, a time window) or held by hand. Every write is journaled and undone on leaving the mode unless it
  was changed by hand meanwhile (`enforce` writes it back instead). `modes.engine` = `legacy` keeps the fixed eco.
- Action modules: power plan, processor maximum state and boost, display-off timeout, NVIDIA GPU power limit and
  driver profile, display refresh rate and brightness (DDC/CI), service state and start type, scheduled task on/off,
  apps closed, Phone Link closed, a command pair from `modes.commands`, and a GPU idle watcher that logs what keeps the
  GPU at full clock. The built-in Eco lists the optional ones off.
- A Power modes panel on the page: the mode in force and why, a status per action, the modes with editors generated
  from each module's settings schema, the Auto rules.
- The admin broker: a SYSTEM scheduled task with a default-deny policy for the actions that need administrator rights
  (services, tasks, GPU power limit, NVIDIA profiles). Its folder and its own copy of the exe sit under
  `%ProgramFiles%\BluettiWatcher\broker` (owned by Administrators), the requests in `%ProgramData%\BluettiWatcherBroker`.
  `install.ps1` sets it up in an elevated shell, as part of the normal install (a shell that is not elevated names the
  step left: `install.ps1 -Broker -Apply`), and then removes the switch's old GPU cap tasks. Run that step again after
  every upgrade: `/api/health` names a missing or older broker, and an older one is also an event and a tray notice at
  start.
- The notification-area icon: the charge, the mains state, a menu with Auto and every power mode, and Windows
  notifications for mains, mode changes, low battery, failures and station faults, warnings and over-temperature,
  each group switchable in `notifications.json` (`GET`/`PUT /api/settings/notifications`).

### Changed

- `actions.eco` and `actions.normal` become the commands `eco` and `normal` run by the built-in Eco's command pair on
  entering and leaving it; under `v2` the station's eco and mains-back no longer run them directly.
- The power-modes routes accept bodies up to 64 KB (4 KB elsewhere). A new mode with a reserved id (`auto` and the
  route names), a null name (400) or past 32 modes (409) is refused.
- The NVIDIA profile is read on entering and leaving a mode, not at every poll.
- A command pair runs only commands named in `config.json` (`modes.commands`): the page picks a name, never an
  executable or arguments.
- Each Bluetooth open is capped at 40 % of `readerTimeoutSec`: an open that hangs is cut and retried inside the same
  poll instead of spending the whole poll.
- The rejected-reading note on the page stands only while the newest reading is the rejected one; a reading accepted
  after it ends the note (the log keeps it). Its reason is translated on the Ukrainian page; logs and the API's text
  stay English.
- `power-mode-flag.ps1` repairs the flag folder as the exe does: one that only inherits its ACL gets its own ACL when
  you own it or it is empty; anything else stays refused.

### Fixed

- A command pair entered before a service restart runs its leave command when the mode is left (the journal, not the
  process's memory, says it was entered).
- Under `v2` a station emergency left in the flag is lifted once mains is back; the built-in Eco's GPU action is a
  valid one (`limit` `min`, the card's own floor); the old `no-hibernate` file becomes `autoHibernate` false; a
  failing write backs off from 1 to 30 minutes and alerts once; the mode journal is compacted; a restart in the same
  mode raises no mode-changed event; the station's eco-on and mains-back are no second tray notice beside the mode
  change.
- The exe's flag writer gives an inherited flag folder its own ACL when you own it or it is empty (an older install
  created it before the first flag write), and a refused flag write alerts once per reason instead of every poll.
- The broker's install refuses when an ancestor of its folders lets the user rename or re-permission them and reads
  each ACL back after setting it; the policy's user is the service task's account, not the elevated caller; every
  broker pattern match has a time-out.
- A cloud device state with every value 0 is no live reading (it was rejected as incomplete for its missing output
  mode): it is a plain miss, replaced by the cloud history's newest point while that is at most
  `cloudHistoryMaxAgeMin` old.
- The cloud fallback reads the station's live state where the official app does (`getDeviceLastAlive`): the Home
  Assistant device list answered every value 0 for an AC200PL while it was online. A live state counts while its
  timestamp is at most `cloudLiveMaxAgeSec` (new, 120) seconds old; an empty or older one falls to the cloud history's
  newest point as before. The device list is read only for the station's serial.

## [1.7.0] - 2026-11-20

### Added

- Reading source: `auto` (Bluetooth, the cloud when it misses), `bluetooth` or `cloud`, set by the `readingSource`
  config key or on the page (saved in `reading-source.json`, in force from the next poll, Use config resets it). A
  source with which nothing would be polled is refused with 409 and the reason.
- BLUETTI cloud sign-in and sign-out from the page, and a cloud state on the page and in `/api/cloud`: a refused token
  refresh is not retried until a new token arrives, and the token is refreshed once a day while the source allows the
  cloud, so it never lapses while Bluetooth answers.
- V2 stations: pack voltage and current, the station's own time to full and to empty, its warnings and faults and its
  temperatures on the page, with events and `stationTempHighC`. A block the station does not answer is marked not
  supported.
- Battery levels rise with the measured drain: at a high drain the warning, stop and emergency come early enough that
  the hibernate comes at its first agreed poll at or under `hibernateAt`. Each raise is at most 10 points over the
  configured level; `hibernateAt` never moves. `/api/now` gives the levels in force as `effectiveThresholds`.
- Mode buttons answer at once and the page says what holds the mode (`modeHold`); a press that replaces one still
  waiting is recorded as a `mode-superseded` event.
- `tools/release.ps1`: checks main, tags, waits for the release workflow and verifies the published zip.

### Changed

- The level after the hibernate warning is named `warning` in `/api/now` (it said `hibernating` while the PC kept
  running above `hibernateAt`). The flag keeps the word `hibernating` for the hook; a state saved under the old name
  still loads.
- `BluettiWatcher.exe` is a console program (its `--help`, `--version` and `power-mode` output reach the terminal); the
  scheduled tasks start its windowless twin `bin\BluettiWatcherService.exe`, and a pending eco end task is pointed at
  the twin when the service starts.

### Fixed

- A mode change can no longer stall the service unseen: flag reads run off the thread pool, a gate held over 20 s is
  logged, and a tool's output is drained within a bound, its lines kept when the rest of its tree is stopped.
- `/api/now?settle=1` answers within the request's time even when the request started late or the power plan read
  hangs. Auto pressed with nothing to poll no longer waits for a reading that never comes.
- Bluetooth: a failed connection is opened once more, and the fields read before the time budget ran out are kept.

### Downgrade

Going back to 1.6 or older: an eco end task registered by 1.7 starts `bin\BluettiWatcherService.exe`, which older
releases do not have. Run `power-mode.ps1 off` before installing the older release, or once after it (README, Update
and uninstall).

## [1.6.0] - 2026-10-28

### Added

- Page header controls: Power and After eco as one grid, the power plan in force as a chip, the language as a text
  toggle in the corner. A refused or failed press shows as one line under the buttons, never again on the note chip.

### Fixed

- Eco: an eco whose Power saver plan or GPU cap did not apply (powercfg or nvidia-smi gave no answer, as right after a
  restart) stayed that way until off, and the page's Eco or the station's next eco only said "already on, kept". Both
  now apply what is missing: Power saver whenever it is not the active plan (a plan to return to that is not recorded
  yet is recorded first, never Power saver), the GPU cap when none is recorded. The eco keeps its start, its end time
  and its end task.
- The page no longer answers every request with an error after one failed read of the active power plan.
- A refused Eco or Max stays under the buttons when After eco is pressed, until the next mode press. A failed After eco
  press shows beside it.
- `service.log` names every `warn:` and `note:` line of an eco, on or off call after its exit line, so a plan or GPU
  step that failed is no longer silent behind `exit 0`.

## [1.5.0] - 2026-10-28

### Download

| File | What it is |
|---|---|
| `bluetti-watcher-1.5.0-win-x64.zip` | The service, the power-mode scripts, the installer and the docs |
| `bluetti-watcher-1.5.0-win-x64.zip.sha256` | Its SHA-256. Check with `(Get-FileHash bluetti-watcher-1.5.0-win-x64.zip).Hash` |

Upgrade: extract the zip, then `pwsh -NoProfile -File install.ps1` (a dry run) and the same with `-Apply`. Your
config, database and history stay.

### Added

- AC200PL over Bluetooth: the grid input voltage and frequency, V1 registers 77 and 80 (both / 10), read in the same
  request as the output voltage (70-80, one read), stored with each reading and shown in `/api/now` `last`
  (`gridVolt`, `gridHz`).
- An alert when the grid voltage goes above 253 V (230 V + 10 %): an event `grid-voltage-high` and the action of the
  same name; it fires again only after the voltage was under 250 V.

### Fixed

- Bluetooth: a late answer is no longer taken for the battery percent (or another field) when a request for the same
  registers was still expected from an earlier poll and a request for other registers of the same size was lost after
  it. Such an answer is now set aside and the registers asked again. Before, after a run of lost answers a field read
  one register at a time (a station refusing a batch) could fill the battery percent, which decides hibernation.

## [1.4.1] - 2026-10-26

### Download

| File | What it is |
|---|---|
| `bluetti-watcher-1.4.1-win-x64.zip` | The service, the power-mode scripts, the installer and the docs |
| `bluetti-watcher-1.4.1-win-x64.zip.sha256` | Its SHA-256. Check with `(Get-FileHash bluetti-watcher-1.4.1-win-x64.zip).Hash` |

Upgrade: extract the zip, then `pwsh -NoProfile -File install.ps1` (a dry run) and the same with `-Apply`. Your
config, database and history stay.

### Fixed

- Eco or Max pressed during a battery emergency now shows why it was refused, right under the mode buttons, in
  English and Ukrainian. Eco is refused at the press, as Max already was (409, code `eco-held`): before, the press was
  accepted, dropped by the service a moment later, and its reason reached the page only at the next minute's refresh.
- Cloud history: the station's serial from a history run is kept in `station.db`, so later runs need no cloud device
  list. The BLUETTI device-list endpoint was seen leaving requests unanswered (the run logged `devices: timed out after
  15 s, again on retry`). A failed device list is still a failed run, named in `service.log`.

## [1.4.0] - 2026-10-26

### Download

| File | What it is |
|---|---|
| `bluetti-watcher-1.4.0-win-x64.zip` | The service, the power-mode scripts, the installer and the docs |
| `bluetti-watcher-1.4.0-win-x64.zip.sha256` | Its SHA-256. Check with `(Get-FileHash bluetti-watcher-1.4.0-win-x64.zip).Hash` |

Upgrade: extract the zip, then `pwsh -NoProfile -File install.ps1` (a dry run) and the same with `-Apply`. Your
config, database and history stay. Requirements and details: [README](https://github.com/vitaliy-shatskiy/bluetti-watcher#quick-start).

### Added

- Cloud history back-fill: with the cloud fallback on, gaps of 10 minutes or more in the last 30 days (the PC was off,
  no source answered) are filled from the station's own 5-minute power curve in the BLUETTI cloud. The filled rows
  carry the reason `cloud history`, and a live reading is never changed. It reads only two statistics endpoints, and
  any other path is refused in code before a request exists. It runs after start, once a day and after a gap ends,
  with at most 4 calls a run and 40 a day, each named in `service.log`. A day the cloud keeps only hourly is skipped.
  `"cloudHistory": false` turns it off ([design.md §4a](docs/design.md#4a-cloud-history-back-fill)).

### Changed

- `install.ps1` requires `-CapacityWh` for a new install and writes it to `config.json`: the battery time no longer
  assumes the 2304 Wh of an AC200PL on another station. An upgrade keeps the existing `config.json`, and the dry run
  names a config without `capacityWh`.

## [1.3.3] - 2026-10-16

### Download

| File | What it is |
|---|---|
| `bluetti-watcher-1.3.3-win-x64.zip` | The service, the power-mode scripts, the installer and the docs |
| `bluetti-watcher-1.3.3-win-x64.zip.sha256` | Its SHA-256. Check with `(Get-FileHash bluetti-watcher-1.3.3-win-x64.zip).Hash` |

Upgrade: extract the zip, then `pwsh -NoProfile -File install.ps1` (a dry run) and the same with `-Apply`. Your
config, database and history stay. Requirements and details: [README](https://github.com/vitaliy-shatskiy/bluetti-watcher#quick-start).

### Fixed

- Bluetooth: after a restart of the PC, Windows did not find a station it had not paired with until something scanned
  for it, so every poll fell back to the cloud. When the station is not found at its address, the watcher now scans for
  it for up to 8 s and opens it again. A station still not found names whether the scan saw it.
- Bluetooth: a reading no longer loses its battery % and AC values when Windows reports a disconnect while the
  connection is set up. That report is ignored until the connection is ready, and a request whose connection dropped,
  timed out or answered garbled is asked once more over a new connection.
- Cloud fallback: a slow cloud answer no longer leaves a grey gap on the chart. Each cloud request may take 15 s
  (was 10 s), and a device list request that got no answer at all (timed out, connection failed) is sent once more
  in the same poll. An answer is never sent again, nor is a token refresh. The log names a second-try answer, and
  a miss names both tries.

## [1.3.2] - 2026-10-16

### Download

| File | What it is |
|---|---|
| `bluetti-watcher-1.3.2-win-x64.zip` | The service, the power-mode scripts, the installer and the docs |
| `bluetti-watcher-1.3.2-win-x64.zip.sha256` | Its SHA-256. Check with `(Get-FileHash bluetti-watcher-1.3.2-win-x64.zip).Hash` |

Upgrade: extract the zip, then `pwsh -NoProfile -File install.ps1` (a dry run) and the same with `-Apply`. Your
config, database and history stay. Requirements and details: [README](https://github.com/vitaliy-shatskiy/bluetti-watcher#quick-start).

### Added

- Dashboard, DTEK hour grid: the hours of today already past show what the station really saw, hatched over the plan,
  minute by minute: green = power was on, red = power was off, grey = no reading. A tooltip lists each phase with its
  clock span and length.

## [1.3.1] - 2026-10-16

### Download

| File | What it is |
|---|---|
| `bluetti-watcher-1.3.1-win-x64.zip` | The service, the power-mode scripts, the installer and the docs |
| `bluetti-watcher-1.3.1-win-x64.zip.sha256` | Its SHA-256. Check with `(Get-FileHash bluetti-watcher-1.3.1-win-x64.zip).Hash` |

Upgrade: extract the zip, then `pwsh -NoProfile -File install.ps1` (a dry run) and the same with `-Apply`. Your
config, database and history stay. Requirements and details: [README](https://github.com/vitaliy-shatskiy/bluetti-watcher#quick-start).

### Fixed

- Dashboard: on screens 2200 px and wider (the page is scaled up there) the tooltips of the chart, the battery ring
  and the tap tooltips on phones appeared far right of the cursor. They now sit next to it.

## [1.3.0] - 2026-10-16

### Download

| File | What it is |
|---|---|
| `bluetti-watcher-1.3.0-win-x64.zip` | The service, the power-mode scripts, the installer and the docs |
| `bluetti-watcher-1.3.0-win-x64.zip.sha256` | Its SHA-256. Check with `(Get-FileHash bluetti-watcher-1.3.0-win-x64.zip).Hash` |

Upgrade: extract the zip, then `pwsh -NoProfile -File install.ps1` (a dry run) and the same with `-Apply`. Your
config, database and history stay. Requirements and details: [README](https://github.com/vitaliy-shatskiy/bluetti-watcher#quick-start).

### Added

- `fittedRuntime` (default `true`): the battery time comes from a loss model (idle draw plus a proportional loss)
  fitted to the station's own discharges, shrunk toward the configured `efficiency` while data are few, with a
  P10-P90 range: `/api/now` adds `hoursLeftLow`, `hoursLeftHigh` and the `runtimeSource` value `model`. Chosen by a
  leave-one-cut-out backtest that ships with the tests; `false` keeps the measured rate and the efficiency formula.
  Early in a cut the model counts the load saving eco mode is about to bring, learned from the station's past eco
  switches (none logged = no change).
- Dashboard: chart ranges 7 and 30 days, a battery card for the last 30 days, and the DTEK schedule as an hour grid
  for today and tomorrow. The DTEK banner says when power came back before the plan or went out outside it.

### Changed

- Dashboard redesign: the battery ring is coloured by the configured levels with a tooltip per zone, charts draw at
  their real width, the layout fits a phone, Full HD and 2K, and texts are shorter. Still one HTML file, no external
  libraries.

## [1.2.0] - 2026-10-14

### Download

| File | What it is |
|---|---|
| `bluetti-watcher-1.2.0-win-x64.zip` | The service, the power-mode scripts, the installer and the docs |
| `bluetti-watcher-1.2.0-win-x64.zip.sha256` | Its SHA-256; check with `(Get-FileHash bluetti-watcher-1.2.0-win-x64.zip).Hash` |

Upgrade: extract the zip, then `pwsh -NoProfile -File install.ps1` (a dry run) and the same with `-Apply`; your
config, database and history stay. Requirements and details: [README](https://github.com/vitaliy-shatskiy/bluetti-watcher#quick-start).

### Added

- `trimWorkingSet` (default `true`): after each poll the process's pages leave its working set, so the Task Manager
  "Memory" column (private working set) drops under 1 MB (0.5 MB idle in `tools/bench.ps1`). Cosmetic: commit
  (private bytes) does not change, and the pages fault back in at the next poll; `false` keeps them.

### Changed

- SQLite is Windows' own `winsqlite3.dll` (System32): the release ships `BluettiWatcher.exe` alone, without
  `e_sqlite3.dll` (1.9 MB less). The SQLite version now follows Windows Update; an existing `station.db` opens as
  before. It needs SQLite 3.24.0 or later in Windows: with an older one (or none) the service does not start, logs
  one `DID NOT RUN` line with the version found and exits with code 3.
- Memory: after each poll the native heaps' free memory is
  decommitted (HeapCompact, HeapOptimizeResources); the data and flag folders come from `%LOCALAPPDATA%` and
  `%ProgramData%` (the shell call only when a variable is missing or not an absolute path), so reading them loads no
  shell32. Private bytes in `tools/bench.ps1`: 4.9 MB idle and 8.3 MB after a page load on a 30-day database (5.2 MB
  and 9.1 MB for 1.1.1 on the same bench). The bench also sends 32 concurrent 30-day `/api/history` requests, three
  times, and fails if the process exits.

## [1.1.1] - 2026-10-14

### Download

| File | What it is |
|---|---|
| `bluetti-watcher-1.1.1-win-x64.zip` | The service, the power-mode scripts, the installer and the docs |
| `bluetti-watcher-1.1.1-win-x64.zip.sha256` | Its SHA-256; check with `(Get-FileHash bluetti-watcher-1.1.1-win-x64.zip).Hash` |

Upgrade: extract the zip, then `pwsh -NoProfile -File install.ps1` (a dry run) and the same with `-Apply`; your
config, database and history stay. Requirements and details: [README](https://github.com/vitaliy-shatskiy/bluetti-watcher#quick-start).

### Added

- `/api/health` `bluetoothEncrypted`: true once the station opened the encrypted Bluetooth handshake (it is read
  through the cloud fallback until the service restarts). Information only: `ok` stays as it is.
- `/api/health` `bluetoothStalled`: true while a Bluetooth read abandoned at its time limit is still running.
  Information only: `ok` stays as it is.

### Fixed

- Bluetooth, one read at a time: a read abandoned at `readerTimeoutSec` plus 2 s (a Bluetooth call that ignored its
  timeout) could still hold its connection when the next poll opened another. While it is alive, a poll starts no
  Bluetooth read (a miss; the line is not repeated while nothing else is logged in between; the cloud fallback
  answers), and the abandoned read releases its connection when it ends. One still running after max(4 x that limit,
  2 minutes) is given up with a log line and the next poll reads again; its late end changes nothing for newer reads.
- Bluetooth, late answers: a reconnect may reuse the radio link, so the answer to a request that timed out could
  still arrive on the next connection, also in the next poll; for one-register reads (the per-field fallback, and the
  battery % of V2 models) every answer has the same byte count, so another register's value (for example AC input or
  DC output W) could be taken as the battery percent. An answer an earlier unanswered request could have sent is now
  set aside and the same registers are asked again, each with its own 5 s wait (still the one read request,
  function 0x03).

## [1.1.0] - 2026-10-14

### Download

| File | What it is |
|---|---|
| `bluetti-watcher-1.1.0-win-x64.zip` | The service, the power-mode scripts, the installer and the docs |
| `bluetti-watcher-1.1.0-win-x64.zip.sha256` | Its SHA-256; check with `(Get-FileHash bluetti-watcher-1.1.0-win-x64.zip).Hash` |

Upgrade: extract the zip, then `pwsh -NoProfile -File install.ps1` (a dry run) and the same with `-Apply`; your
config, database and history stay. Requirements and details: [README](https://github.com/vitaliy-shatskiy/bluetti-watcher#quick-start).

### Added

- THIRD-PARTY-NOTICES.md: the register maps, frame layout and poll flow are ported from bluetti-bt-lib (MIT); a
  release without it fails.
- The page and its API are served compressed (Brotli, else gzip, by `Accept-Encoding`) with an `ETag`: a reload with
  the tag is a `304` with no body.
- `service.log` folds identical repeated lines into one ("repeated N times since HH:mm:ss: ...", at least every
  15 minutes while the line keeps repeating).

### Changed

- The page stops requesting while its tab is hidden, and when seen again loads the history since its last row (a full
  26 hours every 30 minutes) instead of the whole span every minute.
- Footprint: aggressive garbage collection after each poll, and unused runtime features trimmed out of the NativeAOT
  exe; private memory is about 5 MB idle and about 9 MB after a page load on a 30-day database (`tools/bench.ps1`).
- New databases use 1 KB pages (an existing database keeps its page size); the WAL file is capped at 1 MB.
- `service.log`: a missed Bluetooth poll is logged at the first miss, at the turn to "station silent" and every 15th
  after (each miss is still an event row); a power-mode switch logs `power-mode <mode> -> exit N in X ms`.

- DTEK module: a cut shorter than 15 minutes no longer counts in the "usually back N min before/after the plan" median,
  the queue search or the manual queue's hint; it stays on the chart and in the cut history. New `dtekWatcher.minCutMin`
  (default 15, 0 to 1440; 0 = every cut counts as before).
- Bluetooth is read by a built-in reader through the Windows Bluetooth LE stack; Python is no longer needed. Read
  only: Modbus function 0x03 under register 2000 is all it can send, and its only GATT writes are that request and the
  notification subscription; each answer's length and CRC are checked. One connection per poll, the reading fields in
  batched reads (two requests for the AC200PL); a timed-out or invalid answer ends its connection, so a late answer
  never fills another request; the whole read is bounded by `readerTimeoutSec` plus 2 s.
- Bluetooth reads 29 models: the IoT V1 models AC200L, AC200M, AC200PL, AC300, AC500, EB3A, EP500, EP500P and the IoT V2
  models AC2A, AC2P, AC50B, AC60, AC60P, AC70, AC70P, AC180, AC180T, AC180P, AP300, EL10, EL30V2, EL100V2, EP600, EP760,
  EP800, EP2000, Handsfree 1, PR30V2, PR100V2 (the EP600, EP760, EP800 and EP2000 report the battery level only, which cannot tell mains from battery: no Bluetooth reading,
  the cloud fallback answers). A model with no output-mode register (every V2 model, the EB3A) gets the mode from the AC
  powers as the cloud reading does (`BLE_MAINS`, `INVERTER_OUTPUT`). A station that encrypts its Bluetooth link (also when the
  handshake arrives split over notifications) ends the poll with no reading, is not connected to again until the service
  restarts, and the cloud fallback answers. A failed write or a dropped link reconnects like a timeout. A cloud token made
  while the service runs works without a restart. A repeated miss that differs only in its byte counts is one log line.
- The target framework is `net10.0-windows10.0.19041.0` (the WinRT Bluetooth API); NativeAOT stays warning-free.
- The Claude Code hook is part of the exe: `BluettiWatcher.exe hook` replaces `node integrations/claude-code/power-mode.js`
  with the same input, output, flag and state files, and needs no Node.js. Its four rules texts are built into the exe.
  Replace the three hook commands in `settings.json`: [integrations/claude-code](integrations/claude-code/README.md).
- The power-mode switch is part of the exe: `BluettiWatcher.exe power-mode <command>` takes the same commands,
  options, exit codes and output as `power-mode.ps1`, writes the same flag file under the same mutex and task names.
  The service runs it in its own process: no PowerShell and no process start per eco/max switch (a configured
  `powerMode.script` still runs that script through `pwshPath`).
- `power-mode.ps1` and `power-mode-end.ps1` forward to the exe (Windows PowerShell 5.1 or PowerShell 7), so scripts
  and end tasks that call them keep working; `power-mode-flag.ps1` stays the PowerShell reader of the flag.
- The eco end task runs `BluettiWatcher.exe power-mode end` directly (as the user, least privilege, no window): no
  `conhost.exe`, no Windows PowerShell. The GPU tasks are unchanged (System32 `nvidia-smi` only).
- `install.ps1` copies the power-mode scripts after the new exe passed its health check.

### Removed

- Python: the `bluetti-read` venv, `requirements.lock`, `tools/build-venv.ps1`, the writer guard and install.ps1's
  Python 3.12-3.14 requirement. An old config.json still loads: `bleBackend`, `readerPath` and the flag `--reader`
  are ignored and named once in `service.log`. An earlier install's `.venv\` folder in the data directory is no
  longer used; `install.ps1 -Apply` deletes it once the new exe answers.
- `integrations/claude-code/power-mode.js` and its Node test (ported to the .NET tests).

### Fixed

- Read only, forever: 1.0.0's Python library wrote the AC300's battery-pack selector (register 3006, Modbus function
  0x06) on every read. The built-in reader never writes; the AC300 gives its full reading (battery, AC and DC power,
  output mode, inverter voltage and frequency), without its battery packs.

## [1.0.0] - 2026-10-14

First public release: a Windows service that keeps a PC running through power cuts on a BLUETTI power station and
hibernates it safely before the battery runs out.

### Download

| File | What it is |
|---|---|
| `bluetti-watcher-1.0.0-win-x64.zip` | The service, the power-mode scripts, the installer and the docs |
| `bluetti-watcher-1.0.0-win-x64.zip.sha256` | Its SHA-256; check with `(Get-FileHash bluetti-watcher-1.0.0-win-x64.zip).Hash` |

Install: extract the zip, then `pwsh -NoProfile -File install.ps1 -Mac <station address>` (a dry run) and the same
with `-Apply`. Requirements and details: [README](https://github.com/vitaliy-shatskiy/bluetti-watcher#quick-start).

### Added

- Reads the station once a minute over Bluetooth LE, read only; the library's writer is deleted from the venv and the
  service refuses to start while any piece of it is on disk.
- Power cut detected after 3 minutes without mains: eco (Windows Power saver, optional GPU power cap on NVIDIA cards);
  emergency at 20 %, stop at 10 %, hibernate warning at 7 %, hibernation at 5 %; mains back for 3 minutes lifts every
  mode. All thresholds configurable.
- Guards against bad readings: implausible jumps rejected, two agreeing readings before any level acts, a fresh reading
  right before a hibernation, a longer confirmation after the station recalibrates.
- Dashboard on `127.0.0.1` in English and Ukrainian: battery, time left at the current load, power cuts, history
  chart, events; manual control Auto / Eco / Max.
- The power-mode switch (`power-mode/`) and its flag file, readable by other programs.
- Optional `actions`: your own command when eco, emergency, stop, hibernate warning or normal begins.
- Optional wake timer: a PC hibernated in a cut wakes periodically to check whether mains is back.
- Optional DTEK module (Kyiv region): planned outages for your queue, the expected return, and whether the battery
  lasts until then.
- Optional cloud fallback (unofficial, read only) with `BluettiWatcher.exe --cloud-login`.
- Optional hook for AI coding sessions (`integrations/`) that tells running sessions the power mode.
- Installer with a dry run by default; in-place upgrade with a staged exe and a rollback when the health check fails.

### Known issues

- Only the AC200PL is tested; other BLUETTI models may work through `type`.
- A station that keeps recalibrating for a whole cut never lets the PC hibernate: every recalibration restarts the
  long confirmation. The page shows a `hibernate-delayed` note when this happens.
- The optional wake timer (`wakeEveryMinutes`, off by default): if Bluetooth never answers after a timer wake, the PC
  goes wake, hibernate, wake every interval until the station is empty. Verify that the PC wakes from hibernation on
  the RTC timer first (the README explains how) and leave the option off if you cannot watch the first cycles.
- The cloud fallback uses an unofficial API and may stop working if BLUETTI changes it.
- The release is not code-signed; check the `.sha256` before running it.

Source at this tag: [v1.0.0](https://github.com/vitaliy-shatskiy/bluetti-watcher/tree/v1.0.0)

[Unreleased]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v2.0.1...HEAD
[2.0.1]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v2.0.0...v2.0.1
[2.0.0]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.10.6...v2.0.0
[1.10.6]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.10.5...v1.10.6
[1.10.5]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.10.4...v1.10.5
[1.10.4]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.10.3...v1.10.4
[1.10.3]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.10.2...v1.10.3
[1.10.2]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.10.1...v1.10.2
[1.10.1]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.10.0...v1.10.1
[1.10.0]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.9.0...v1.10.0
[1.9.0]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.8.1...v1.9.0
[1.8.1]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.8.0...v1.8.1
[1.8.0]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.7.0...v1.8.0
[1.7.0]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.6.0...v1.7.0
[1.6.0]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.5.0...v1.6.0
[1.5.0]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.4.1...v1.5.0
[1.4.1]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.4.0...v1.4.1
[1.4.0]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.3.3...v1.4.0
[1.3.3]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.3.2...v1.3.3
[1.3.2]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.3.1...v1.3.2
[1.3.1]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.3.0...v1.3.1
[1.3.0]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.2.0...v1.3.0
[1.2.0]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.1.1...v1.2.0
[1.1.1]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.1.0...v1.1.1
[1.1.0]: https://github.com/vitaliy-shatskiy/bluetti-watcher/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/vitaliy-shatskiy/bluetti-watcher/releases/tag/v1.0.0
