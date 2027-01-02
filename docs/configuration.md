# Configuration

Every key of `config.json` and `notifications.json`. The rules these values feed are in [design.md](design.md); the HTTP
routes are in [api.md](api.md).

## config.json

- Location: `config.json` in the data directory (`%LOCALAPPDATA%\bluetti-watcher`), or the file `--config` names;
  `--data-dir` moves the directory it is looked up in.
- Order: built-in defaults, then the file, then the command-line flags. A key left out keeps its default.
- Keys are camelCase and case-sensitive: `MAC` is ignored, only `mac` is read (the installer refuses a wrong-case
  `mac` or `wakeTaskName`). `//` comments are allowed. Backslashes in strings are written `\\`.
- A change takes effect at the next start of the service:
  `Stop-ScheduledTask BluettiWatcher; Start-ScheduledTask BluettiWatcher`.
- A file that does not parse (bad JSON, a wrong type, an unknown `readingSource`) stops the start: the exe prints
  `COULD NOT RUN: <why>` and exits 2.

### Example

No key is required. Without `mac` and `station.json` the service serves the page, names the missing station in
`/api/health` `problem` (`sources: setup`) and polls nothing, unless a cloud sign-in lets the cloud alone read the
station. The page's setup card finds the station by a Bluetooth scan, or takes a model of the signed-in cloud account,
and saves it to `station.json`.

A fuller file. Every value shown is the default except `mac`, `capacityWh`, `actions`, `modes.commands` and the
`dtekWatcher` values, which are examples:

```json
{
  "mac": "AA:BB:CC:DD:EE:FF",
  "type": "AC200PL",
  "capacityWh": 2048,
  "efficiency": 0.85,

  "pollSec": 60,
  "fastPollSec": 60,
  "fastBelow": 25,
  "readerTimeoutSec": 30,
  "stationTempHighC": 60,

  "emergencyAt": 20,
  "stopAt": 10,
  "warnAt": 7,
  "hibernateAt": 5,

  "powerModeTimeoutSec": 60,
  "actionTimeoutSec": 30,
  "actions": {
    "grid-voltage-high": "cmd /c echo grid high >> C:\\Temp\\grid.log"
  },

  "modes": {
    "engine": "v2",
    "commands": {
      "backup-pause":  { "exe": "C:\\Program Files\\Backup\\backup.exe", "args": ["pause"],  "timeoutSec": 30 },
      "backup-resume": { "exe": "C:\\Program Files\\Backup\\backup.exe", "args": ["resume"], "timeoutSec": 30 }
    }
  },

  "wakeEveryMinutes": 0,

  "readingSource": "auto",
  "port": 18940,
  "tray": true,

  "dtekWatcher": {
    "enabled": true,
    "queues": ["GPV1.1"],
    "group": "GPV1.1"
  }
}
```

### Station

| Key | Type | Default | Meaning |
|---|---|---|---|
| `mac` | string | none | The station's Bluetooth address, `AA:BB:CC:DD:EE:FF` (the BLUETTI app or Windows Bluetooth settings show it). Not needed when the cloud alone reads the station, or when a station is saved on the page (`station.json` wins over `mac` and `type`). An address that does not parse is reported in `/api/health` `problem`. |
| `type` | string | `AC200PL` | The model as BLUETTI names it; also matched against the cloud's device model. Bluetooth reads the 29 models listed in [bluetti-protocol.md](bluetti-protocol.md). Any other name is read through the cloud alone while the cloud is on; otherwise it is reported in `/api/health` `problem` and nothing is polled. |
| `capacityWh` | int or null | model table | Optional battery capacity, Wh, for the battery-time formula. Omitted or `null`: built-in nominal capacity for known fixed-battery models (for example `2304` for `AC200PL`, `1024` for `EL100V2`), or `null` (unknown) for modular (`AC300`, `AC500`, `EP600`, `EP760`, `EP800`, `EP2000`) and unknown models. Explicit 0 or negative stays unknown (`null`) with a warning at start. Editable on the page (`Settings → More settings`, saved in `capacity.json`, 50–100 000 Wh) without touching `config.json`. `install.ps1 -CapacityWh` writes it into a new config. |
| `efficiency` | number | 0.85 | Inverter efficiency for the battery-time formula until a learned value exists; below 0.4 it counts as 0.4, above 1 as 1. |

### Polling and readings

| Key | Type | Default | Meaning |
|---|---|---|---|
| `pollSec` | int | 60 | Seconds between readings, at least 1. |
| `fastPollSec` | int | 60 | Seconds between readings while mains is off and the battery is under `fastBelow`, at least 1. |
| `fastBelow` | number | 25 | Battery percent under which `fastPollSec` applies. |
| `readerTimeoutSec` | int | 30 | Time limit of one Bluetooth read (connect, every request, disconnect). |
| `stationTempHighC` | int | 60 | V2 stations: a station temperature above this, °C, writes a `station-hot` event and runs its action; re-armed 5 °C under it. |
| `maxGapSec` | int | 600 | A gap between accepted readings longer than this resets the decision state. At least 3 x the longer of `pollSec` and `fastPollSec`, so a missed reading never resets it: raise it with a longer interval (`pollSec` 600 needs `maxGapSec` 1800). A shorter one is raised to that at start and named in `/api/health` `problem` and the log (`CONFIG - ...`); an interval under 1 second is refused at start: `COULD NOT RUN: ...`, exit 2. |
| `socRatePerMin` | number | 5 | Largest plausible SOC change, points per minute. |
| `socJumpFloor` | number | 3 | The allowed SOC change is never under this many points. |
| `jumpWindowSec` | int | 120 | A reading accepted after a silence whose SOC change exceeds the rate over this many seconds counts as a rebase for hibernate. |
| `silentAfter` | int | 3 | Misses in a row before the station is reported silent. |

### Mains and battery levels

| Key | Type | Default | Meaning |
|---|---|---|---|
| `mainsLostSec` | int | 180 | No AC input this long: the cut begins. |
| `mainsBackSec` | int | 180 | AC input held this long: the cut ends. |
| `emergencyAt` | number | 20 | Percent: station emergency. |
| `stopAt` | number | 10 | Percent: stop (the flag says critical). |
| `warnAt` | number | 7 | Percent: hibernate warning. |
| `hibernateAt` | number | 5 | Percent: the PC hibernates. `emergencyAt`, `stopAt`, `warnAt` and `hibernateAt` are raised at a high measured drain (design.md, Battery levels and hibernate). |
| `agreeSec` | int | 90 | Two agreeing readings at least this far apart confirm a level. |
| `hibernateAfterWarnSec` | int | 180 | Hibernate waits at least this long after the warning. |
| `rebaseHibernateConfirmSec` | int | 600 | After a rebase in the cut, hibernate needs this long at or under `hibernateAt`, counted from the latest rebase. |
| `batteryRefreshSec` | int | 600 | On battery, the reading is written into the flag at least this often. |

### Battery time

| Key | Type | Default | Meaning |
|---|---|---|---|
| `rateWindowMin` | int | 60 | Minutes of readings off mains the measured discharge rate looks back over. |
| `rateMinDrop` | number | 3 | Least SOC drop, points, the measured rate needs; with less the efficiency formula stands. |
| `rateMinSpanMin` | int | 20 | Least span, minutes, the measured rate needs. |
| `fittedRuntime` | bool | true | Battery time from a loss model fitted to this station's own discharges, with a P10-P90 range. `false` = the measured rate and the efficiency formula only. |

### Power mode and actions

| Key | Type | Default | Meaning |
|---|---|---|---|
| `powerMode.script` | string | not set | Not set: the switch runs inside the service (`BluettiWatcher.exe power-mode`). Set: this `power-mode.ps1` runs through `pwshPath` instead. |
| `powerMode.flagPath` | string | `%ProgramData%\BluettiWatcher\power-mode.json` | The flag file (`POWER_MODE_FILE`). |
| `powerMode.mutex` | string | `Local\BluettiWatcherPowerMode` | The named mutex guarding the flag (`POWER_MODE_MUTEX`). A flag path set while this is left at its default is logged at start and written as a `config-warning` event: set both or neither. |
| `powerMode.taskPrefix` | string | `BluettiWatcherEco` | Prefix of the switch's scheduled tasks (`<prefix>End`, `<prefix>GpuCap`, `<prefix>GpuRestore`; `POWER_MODE_TASK_PREFIX`). |
| `powerMode.extraReaders` | string[] | `[]` | Local accounts allowed to read the flag folder besides the user, SYSTEM and Administrators (`POWER_MODE_EXTRA_READERS`, comma-joined). Each name: ASCII letters, digits, `_ . -` and space, 1-64 characters. One invalid name = none passed, and `/api/health` `problem` names it. |
| `flagPath` | string | not set | Alias of `powerMode.flagPath`; `powerMode.flagPath` wins when both are set. |
| `pwshPath` | string | `pwsh.exe` | PowerShell 7, used only for a configured `powerMode.script`. |
| `powerModeTimeoutSec` | int | 60 | Clamped to 1-600. Time limit of each power-mode command and wake-task command; a command over it is killed and counts as failed. |
| `actionTimeoutSec` | int | 30 | Clamped to 1-600. Time limit of each `actions` entry. |
| `actions` | object | none | Commands run on a state or alert, below. |
| `dryRun` | bool | false | Test mode (also `--dry-run`): every power-mode command, mode action, `actions` command, wake and hibernation is logged instead of run, and nothing decided is kept for a later real run ([design.md](design.md#6-battery-levels-and-hibernate), kill switch). |
| `modes.engine` | string | `v2` | `v2`: user-defined power modes with Auto rules, managed on the page or through the [API](api.md#power-modes-modesengine--v2); they are stored in `modes.json`, not here. `legacy`: the fixed eco and the page's Auto / Eco / Max. Any other value = `legacy`, named in the log. |
| `modes.commands` | object | `{}` | Named commands the `command.pair` action may run: `{ "<name>": { "exe", "args", "timeoutSec" } }`. Only this file defines them; a mode, the page and the API pick a name, never an executable or an argument. |
| `modes.commands.<name>.exe` | string | `""` | The executable. An entry with an empty `exe` is ignored. |
| `modes.commands.<name>.args` | string[] | `[]` | Its arguments, passed as a list (no shell). |
| `modes.commands.<name>.timeoutSec` | int | 30 | Clamped to 1-600 when run; the command is killed past it. A non-zero exit is a failed action. |
| `modes.openRgbPath` | string | `""` | `OpenRGB.exe` for the `rgb.lighting` action. Empty = `Program Files\OpenRGB` or `%LOCALAPPDATA%\Programs\OpenRGB`. |

`actions` keys:

| Key | Runs when |
|---|---|
| `eco` | The cut begins (eco on), or the page's Eco is applied. `legacy` engine only, see below. |
| `normal` | Mains is back, or the page's Max or an Auto that lifts the page's Eco is applied. `legacy` engine only. |
| `emergency` | The battery reaches `emergencyAt`. |
| `stop` | The battery reaches `stopAt`. |
| `hibernate-warn` | The hibernate warning is given. |
| `grid-voltage-high` | The grid input rises above 253 V; again only after it fell under 250 V. |
| `station-warning`, `station-fault`, `station-alarm-cleared`, `station-hot` | V2 stations: a station warning or fault appears, they clear, or a temperature passes `stationTempHighC`. |

Each value is one command line: an executable and its arguments, started directly with no shell (a pipe, redirect or
shell built-in needs `cmd /c ...`), windowless, within `actionTimeoutSec`. It gets the environment `POWER_MODE_FILE`,
`POWER_MODE_MUTEX`, `POWER_MODE_TASK_PREFIX` and `POWER_MODE_EXTRA_READERS`. Its exit code and the first 300
characters of its output are written as an `action` or `action-failed` event; a missing, failing or hanging command
never changes a decision. A battery-state command runs once per entry into that state per cut.

Under `modes.engine` = `v2`, `actions.eco` and `actions.normal` do not run on their own. They become the named commands
`eco` and `normal` (split by the Windows argument rules, with `actionTimeoutSec` as their limit), unless
`modes.commands` already defines those names; the built-in Eco mode's command pair runs them on entering and leaving
Eco.

### Wake during a cut

See [design.md](design.md#8-wake-during-a-cut).

| Key | Type | Default | Meaning |
|---|---|---|---|
| `wakeEveryMinutes` | int | 0 | A hibernation during a cut arms the wake task this many minutes ahead; clamped to 10-1440. 0 = off. |
| `wakeReadSec` | int | 300 | After a timer wake with no accepted reading for this long, the PC hibernates again; clamped to 60-3600 (0 or less = 300). |
| `wakeFloorPercent` | number or null | null | At or under this battery percent no wake is armed. null = `hibernateAt` - 5, at least 0; kept within 0..`hibernateAt`; 0 = no floor. |
| `wakeTaskName` | string | `BluettiWatcherWake` | The wake task the installation registers. |

### Cloud fallback

See [design.md](design.md#4-cloud-fallback).

| Key | Type | Default | Meaning |
|---|---|---|---|
| `readingSource` | string or null | null | `auto`: Bluetooth first, the cloud when it misses; `bluetooth`: never the cloud; `cloud`: never Bluetooth (no `mac` needed). null = `auto`, or `bluetooth` when `cloudEnabled` is `false`. A choice saved on the page (`reading-source.json`: the old single choice, or the per-source switches, where every source may be off) wins over this key until it is cleared. |
| `cloudEnabled` | bool or null | null | Read under the `auto` source only: null = on while the token file exists; `true` on; `false` off. |
| `cloudTokenPath` | string or null | null | The token file; null = `cloud-token.json` in the data directory. Written by the page's sign-in or `--cloud-login`. |
| `staleLoadW` | number | 100 | A cloud reading off mains at or above this AC load, W, whose SOC has not moved for `staleAfterMin` is stale (a miss). |
| `staleAfterMin` | int | 30 | Minutes for that check; 0 or less = no check. |
| `cloudHistory` | bool or null | null | Gaps in the stored history filled from the cloud's 5-minute history. null or `true` = on while the source allows the cloud and the token file exists · `false` = off (also no history stand-in reading). |
| `cloudHistoryMaxAgeMin` | int | 10 | When the cloud has no live state, the cloud history's newest point counts as the reading while it is at most this many minutes old; 0 or less = never. |
| `cloudLiveMaxAgeSec` | int | 120 | The cloud's live state counts as a reading while its timestamp is at most this many seconds off the clock; 0 or less = never a live reading. |

### Service

| Key | Type | Default | Meaning |
|---|---|---|---|
| `port` | int | 18940 | HTTP port on 127.0.0.1 (also `--port`). |
| `lockWaitSec` | int | 30 | Clamped to 0-600. A start waits this long for an older instance to release the port's lock; past it the exe exits 2. |
| `dataDir` | string | `%LOCALAPPDATA%\bluetti-watcher` | Database, log and state files. `--data-dir` sets it too, and also moves where `config.json` is looked up; this key does not. |
| `rawRetentionDays` | int | 30 | Raw readings are kept this many days, then folded into 5-minute aggregates. |
| `tray` | bool | true | The notification-area icon and the Windows notifications; shown only in an interactive session. `false` or `--no-tray` = neither. Which notifications show: [notifications.json](#notifications-notificationsjson). |
| `updateCheck` | bool | true | Asks `github.com` once a day for the latest signed release, and once more right before an automatic installation ([design.md](design.md#18-self-update)). The requests go out directly, never through a proxy. `false`, or a dry run = no update request at all: no notice, no Update button, nothing installed. The automatic switch is not a key: it is set on the page. |
| `trimWorkingSet` | bool | true | After each poll the process's pages leave its working set (Task Manager "Memory" drops; commit does not change). `false` keeps them. |

### Outage schedule (`dtekWatcher`)

Off by default; while off it makes no request. `"dtekWatcher": null` = off. A value out of range turns the module off
with the reason on the page; the service runs on. See
[design.md](design.md#11-dtek-module-planned-outages-kyiv-region).

| Key | Type | Default | Meaning |
|---|---|---|---|
| `enabled` | bool | false | Turns the module on. A schedule URL saved on the page turns it on too. |
| `datasetUrl` | string | `https://raw.githubusercontent.com/uapowerguardkit/outage-data-ua/main/data/kyiv-region.json` | The primary schedule source; plain https on the default port, no user info. Either the DTEK dataset (`fact` and `lastUpdated`) or a root array of days by queue number (format B, such as `https://be-svitlo.oe.if.ua/schedule-by-queue?queue=4.1`; queue `4.1` is `GPV4.1`). A URL saved on the page (`outage-source.json`) wins until it is cleared; a changed URL drops the schedule held and its history. |
| `staleAfterMin` | int | 90 | The schedule is stale when its source last confirmed it longer ago than this. The default dataset's collector checks every few minutes, whether the schedule changed or not. |
| `minCutMin` | int | 15 | 0-1440. A cut shorter than this many minutes counts in no schedule statistic (the usual lateness, the queue search, the manual queue's hint); it stays in the chart and the cut history. 0 = every cut counts. |
| `queues` | string[] | null | The house's queues, such as `GPV1.1`. Without them (and without `site`) the module cannot tell which queue is yours. |
| `group` | string, string[] or null | null | The queue to follow, a hint real cuts can refute. An array = a set whose planned outage is the union: at most 4 queues. |
| `site` | bool | false | Opt-in. `true` = the distributor's website is also read the way a browser does: plan edits arrive sooner, and with `city`, `street` and `house` it names the house's queues and current outage. Use of the site is subject to its own terms. |
| `host` | string | `www.dtek-krem.com.ua` | The site's host; with the dataset's host the only hosts a request may go to. Must be a plain host name. |
| `city`, `street`, `house` | string | `""` | Optional address, sent to the site only. |

### Ignored keys

`bleBackend` and `readerPath` (and the flag `--reader`) are accepted and ignored; `service.log` names them at start.

## Notifications (`notifications.json`)

A file of its own in the data directory, written by the service on `PUT /api/settings/notifications`
([api.md](api.md#get-apisettingsnotifications-put-apisettingsnotifications)); a change applies to the next notification,
no restart. Missing file = every group on. An unreadable file, an unknown key or a non-boolean value: `service.log`
names it and every group stays on until the next change rewrites the file.

| Key | Type | Default | Notifications |
|---|---|---|---|
| `enabled` | bool | true | Every notification; false silences them all and keeps each group's own value. |
| `mains` | bool | true | Mains lost, mains back (the confirmed cut). |
| `modeChanges` | bool | true | Modes the service changed itself: eco on, modes lifted when mains is back, a mode the Auto rules put in force (`v2`), a page choice dropped. A mode the user picked (page, tray, command line) shows none. |
| `lowBattery` | bool | true | Battery emergency, stop, the hibernate warning. |
| `failures` | bool | true | A power-mode command or action that failed, a mode choice refused, an admin broker older than the service. |
| `faults` | bool | true | Station faults and warnings, the grid voltage alert. |
| `overTemperature` | bool | true | A station temperature above `stationTempHighC` (V2 stations). |
| `updates` | bool | true | A newer release is out (once per version), an update installed, an update failed. |

```json
{ "enabled": true, "mains": true, "modeChanges": false, "lowBattery": true, "failures": true, "faults": true, "overTemperature": true, "updates": true }
```

## Other files in the data directory

Not configuration files; listed so they are not edited by hand by mistake.

| File | Written by | Meaning |
|---|---|---|
| `modes.json` | the power-modes API | Modes, Auto rules, selection, `autoHibernate`. Change it through the [API](api.md#power-modes-modesengine--v2). |
| `modes-journal.jsonl` | the power-modes engine | What each mode wrote and what it must restore. |
| `reading-source.json` | `PUT /api/reading-sources/{id}`, `POST /api/reading-source` | The page's source switches `{"enabled": ["bluetooth", "cloud"]}` (possibly empty: no station), or the old single choice `{"readingSource": "auto"}`. |
| `station.json` | `PUT /api/setup/station` | The station picked on the page, `{"address", "model"}`; `address` is `""` for a model picked from the cloud account; wins over `mac` and `type`. Deleting it (`DELETE /api/setup/station`) returns to config.json. |
| `capacity.json` | `PUT /api/settings/capacity` | Battery capacity override saved on the page, `{"capacityWh": <50..100000>}`; wins over `config.json` and the model table. Deleted when cleared on the page or on a station switch. |
| `outage-source.json` | `PUT /api/settings/outage-schedule` | The schedule URL saved on the page; wins over `dtekWatcher.datasetUrl` and turns the module on. Deleting it returns to config.json. |
| `cloud-token.json` | the cloud sign-in | The BLUETTI cloud token (default `cloudTokenPath`). |
| `no-hibernate` | you | An empty file: no hibernation. `legacy` engine: read on every poll; `v2`: carried into `autoHibernate` false at start and renamed `no-hibernate.migrated`. |
| `update-state.json` | the service | The automatic update switch, the last check, the release on offer, an installation under way and the last one that failed. Missing = the switch is off. One that does not parse is kept as `update-state.json.bad` and counts as missing. |
| `update\` | the service, `--update-run` | One folder per version: the downloaded zip, its `update.json` and, during an update, the unpacked release. Beside them the request to the installer and its result. Old folders are removed by the service. |
| `update.log` | `--update-run` | The output of the installer in an update; begun anew past 1 MB. |
| `install.lock` | `--install`, `--uninstall` | Held open during a run, so only one of them is at work. The file stays; without a run it means nothing. |
| `station.db`, `service.log` | the service | Readings, events and state; the log. |

`power-mode.service.json` beside the flag file is the running service's port, process id and start time for the power-mode command (`v2`); the
service writes it at start and deletes it at stop. `power-mode.config.json` there belongs to the power-mode switch
([power-mode/README.md](../power-mode/README.md#configuration)).

## Command line

```text
BluettiWatcher.exe [--config <file>] [--data-dir <dir>] [--port <n>] [--flag <file>] [--power-mode <script>] [--dry-run] [--no-tray]
BluettiWatcher.exe --cloud-login [--data-dir <dir>]
BluettiWatcher.exe power-mode <args>
BluettiWatcher.exe hook
BluettiWatcher.exe --install [--dry-run] [--port <n>] [--allow-downgrade] [--unattended | --repair]
BluettiWatcher.exe --uninstall [--delete-data | --wake-only]
BluettiWatcher.exe --broker
BluettiWatcher.exe --broker-update
BluettiWatcher.exe --broker-allow service|task|profile|inspector <name>
BluettiWatcher.exe --help | -h | /? | --version
```

| Flag | Sets |
|---|---|
| `--config <file>` | The config file. |
| `--data-dir <dir>` | `dataDir`, and the directory `config.json` is read from. |
| `--port <n>` | `port`. |
| `--flag <file>` | `powerMode.flagPath`. |
| `--power-mode <script>` | `powerMode.script`. |
| `--dry-run` | `dryRun` = true. |
| `--no-tray` | `tray` = false. |
| `--cloud-login` | Signs in to the BLUETTI cloud in the browser, writes the token file and exits. |

- `power-mode <args>` runs the power-mode switch ([power-mode/README.md](../power-mode/README.md)); `hook` is the
  Claude Code hook ([integrations/claude-code/README.md](../integrations/claude-code/README.md)); `--broker` is the
  admin broker's run (started by the SYSTEM task `BluettiWatcherBroker`); `--broker-update` replaces the broker's exe by
  the downloaded signed release's, elevated and only from that exe itself (the page's button starts it);
  `--broker-allow` adds a target to the broker policy and needs an elevated shell.
- `--install` installs or updates the program for the current user from the release folder the exe lies in, `--uninstall`
  removes it ([design.md](design.md#17-installation-upgrade-and-swap)):

| Flag | Does |
|---|---|
| `--install --dry-run` | Prints every step and what is in the way, and changes nothing. |
| `--install --port <n>` | The port of the page; without it the installed one stays, else 18940. |
| `--install --allow-downgrade` | Replaces a newer version by this one. |
| `--install --unattended` | What the update runs: only the shortcuts that exist are written again. |
| `--install --repair` | Puts a cut installation right and swaps nothing in. |
| `--uninstall --delete-data` | The settings and the history go too. |
| `--uninstall --wake-only` | Removes the wake task alone. |

  `--install` exits 0 installed, 1 not installed, 2 could not run, 3 the new version did not answer, 4 another step failed
  after the swap (both with `--unattended` only), 5 a newer version is installed, 6 installed and running, but a later step
  failed. `--uninstall` exits 0 removed, 1 something stayed, 2 nothing was changed. Both end by themselves, after 4 and 5
  minutes. With any code but 0 the last line on standard error is `[code] sentence`:

| Code | Means |
|---|---|
| `busy` | Another installation, update or removal is running. |
| `port-taken` | Another program, named, listens on the port. |
| `disk-full` | No room on the disk. |
| `no-answer` | The new version did not answer. |
| `file-held` | Another program holds a file, which is named. |
| `task-refused` | Windows refused the scheduled task. |
| `needs-admin` | The logon task was made by an administrator's shell: run Setup or `--install` once as administrator. |
| `other-user` | Started under another account than the one signed in to Windows. |
| `in-place` | The installed exe itself was started, not the one of a release. |
| `downgrade` | A newer version is installed. |
| `timed-out` | It took too long and was stopped. |
| `warning` | Exit 6: the step that failed. |
| `failed` | Anything else; the sentence says what. |

- `--help` and `--version` print and exit 0, and win over every other word on the line.
- A flag that takes a value refuses a missing value or one that starts with `--`; an unknown flag or word exits 2.
- Exit codes: 0 stopped, printed or token saved; 1 the cloud login failed, or the broker refused; 2 could not run (bad
  arguments, a config that does not parse, another instance past `lockWaitSec`, the port taken); 3 Windows' SQLite missing or older than
  3.24.0.
- The exe is a console program: a terminal waits for it and gets its exit code. The logon task starts
  `BluettiWatcherService.exe`, the same exe without a console window.

## Environment of the power-mode scripts

`power-mode/*.ps1` read `POWER_MODE_FILE`, `POWER_MODE_MUTEX`, `POWER_MODE_TASK_PREFIX` and
`POWER_MODE_EXTRA_READERS`, with the defaults of `powerMode` above (no extra readers). The service sets all four for
every child it starts; set them yourself when running the scripts by hand with non-default names. Without
`POWER_MODE_FILE`, the command line (`BluettiWatcher.exe power-mode`, and the scripts that call it) takes the names the
installed service reads from `%LOCALAPPDATA%\bluetti-watcher\config.json`: the flag (`powerMode.flagPath`, then
`flagPath`), `powerMode.mutex`, `powerMode.taskPrefix` and `powerMode.extraReaders`; any of the other three set in the
environment wins. No config file, one that does not load, or a flag that is not a full path gives the defaults. The
Claude Code hook (`BluettiWatcher.exe hook`) finds the flag the same way.
