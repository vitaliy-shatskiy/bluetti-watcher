<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/media/hero-dark.svg">
  <img alt="Bluetti Watcher: mains lost, eco, 20 %, 10 %, 5 % hibernate, mains back" src="docs/media/hero-light.svg" width="100%">
</picture>

<h3>Keeps your Windows PC running through power cuts on a BLUETTI station, and hibernates it before the battery is empty.</h3>

<p>
  <a href="https://github.com/vitaliy-shatskiy/bluetti-watcher/actions/workflows/ci.yml"><img alt="CI" src="https://img.shields.io/github/actions/workflow/status/vitaliy-shatskiy/bluetti-watcher/ci.yml?branch=main&label=CI"></a>
  <a href="https://github.com/vitaliy-shatskiy/bluetti-watcher/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/vitaliy-shatskiy/bluetti-watcher"></a>
  <img alt="Windows 10/11 x64" src="https://img.shields.io/badge/Windows%2010%2F11-x64-0078D6">
  <a href="LICENSE"><img alt="License: MIT" src="https://img.shields.io/badge/license-MIT-3DA639"></a>
</p>

<p><b>English</b> · <a href="README.uk.md">Українська</a></p>

<p><a href="#install">Install</a> · <a href="#what-happens-in-a-cut">What happens in a cut</a> · <a href="#power-modes">Power modes</a> · <a href="#supported-stations">Stations</a> · <a href="#faq">FAQ</a> · <a href="docs/configuration.md">Configuration</a></p>

</div>

- For a Windows desktop that runs on a BLUETTI power station through power cuts.
- Without it the PC dies mid-work when the battery runs out; with it the PC hibernates first, open programs kept.
- When mains is lost the PC switches to a power-saving mode; when mains is back every change is undone.
- It shows the charge, the load and how long the battery lasts, learned from your own past cuts.
- It reads your planned outage schedule and says whether the battery lasts until mains returns.
- At first run you pick your station on the page, found over Bluetooth or in your BLUETTI account; it is only read.

**[Download Setup](https://github.com/vitaliy-shatskiy/bluetti-watcher/releases/latest)** (`bluetti-watcher-<version>-setup.exe`), start it, press **Install**, pick your station. [More](#install)

<p align="center">
  <a href="docs/media/demo.mp4"><img src="docs/media/demo.webp" alt="The dashboard through a simulated power cut: mains lost, eco, the battery draining" width="820"></a>
</p>

> [!IMPORTANT]
> An independent project, not affiliated with or endorsed by BLUETTI. Download it only from
> [this repository's releases](https://github.com/vitaliy-shatskiy/bluetti-watcher/releases/latest).

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/media/how-en-dark.svg">
  <img alt="Bluetooth and the BLUETTI cloud, one switch each, and an optional outage schedule go into Bluetti Watcher; it runs power modes, hibernation, a flag file, the dashboard and the tray" src="docs/media/how-en-light.svg" width="100%">
</picture>

## What you get

- **Bluetooth reader built in**: 29 BLUETTI models, read only, nothing else to install.
- **Power modes**: Normal, Eco, Max and your own, picked by Auto rules or by hand; every change undone on leaving.
- **Safe hibernation**: levels act only on two agreeing readings; implausible jumps are rejected.
- **Battery time learned from your station**: a loss model fitted to your past cuts, with a likely range.
- **Dashboard** in English or Ukrainian (Settings → Language): battery, load, time left, cut history, charts from 1 hour to 30 days; fits a phone.
- **Tray icon and Windows notifications**: mains lost and back, a mode the program switched, low battery, failures,
  station alarms; all off with one switch.
- **Outage schedule**: planned outages on the battery chart, the charge expected when mains returns.
- **BLUETTI cloud**: a second reading source, or the only one where Bluetooth does not reach the station.
- **Optional**: wake during a cut, Claude Code integration.
- **One NativeAOT exe**, a per-user scheduled task, no window, no elevation for the service.

## What happens in a cut

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/media/flow-dark.svg">
  <img alt="Battery level through one power cut and what happens at each default threshold" src="docs/media/flow-light.svg" width="100%">
</picture>

| When (defaults) | What happens |
|---|---|
| Mains lost for 3 minutes | Auto switches to Eco: the Windows Power saver plan plus the Eco actions you turned on |
| Battery at 20 % | Emergency: the flag file tells programs that read it to wind down |
| Battery at 10 % | Stop: the flag says critical, a signal to save work and stop |
| Battery at 7 % | Hibernate warning |
| Battery at 5 % | The PC hibernates, after a fresh reading agrees |
| Mains back for 3 minutes | Auto switches back to Normal; every setting Eco changed is restored |

Every threshold is configurable ([configuration.md](docs/configuration.md#mains-and-battery-levels)). At a high measured
drain the levels are raised so the PC still hibernates in time. The rules in full: [docs/design.md](docs/design.md).

<a id="quick-start"></a>

## Install

1. Download `bluetti-watcher-<version>-setup.exe` from
   [the latest release](https://github.com/vitaliy-shatskiy/bluetti-watcher/releases/latest) and open it with a double click.
2. Windows may say **Windows protected your PC**. Press **More info**, then **Run anyway**. Windows says this about every
   program without a paid signing certificate, and this one has none.
3. Press **Install**, then **Finish**. The page of Bluetti Watcher opens in your browser.
4. Choose your station on the page: **Find by Bluetooth** searches nearby, **Pick from my BLUETTI account** lists the
   stations of your account and needs no Bluetooth.

<p align="center">
  <img src="docs/media/installer-en.png" alt="The first window of Setup: Install Bluetti Watcher, with the buttons Install and Cancel" width="420">
</p>

Needs Windows 10 or 11 (64-bit), Chrome or Edge, and Bluetooth unless the BLUETTI cloud reads the station. It is installed
for your Windows account only and asks for no administrator rights.

<p align="center">
  <img src="docs/media/setup.png" alt="The setup card: a station found by Bluetooth and the stations of a BLUETTI account, each with its Use this station button" width="820">
</p>

<details>
<summary>The zip and the command line, checking the download, the admin broker</summary>

**Check the download.** Beside each file lies its `.sha256`; `Get-FileHash <file>` must print the same hash.

**The zip** `bluetti-watcher-<version>-win-x64.zip` holds the same files. Extract it and run, in any terminal in that folder:

```powershell
.\bin\BluettiWatcher.exe --install --dry-run   # every step and what is in the way; changes nothing
.\bin\BluettiWatcher.exe --install             # install or update; --help lists the options
```

The older way still works and needs PowerShell 7: `pwsh -NoProfile -File install.ps1` (dry run), then with `-Apply`.
`-Mac AA:BB:CC:DD:EE:FF` and `-CapacityWh <Wh>` put the station and its battery capacity into a new `config.json`; the page
sets both too (Settings → More settings). When Windows refuses the script as not signed, run
`Get-ChildItem -Recurse | Unblock-File` in the folder first.

**What is installed:** `%LOCALAPPDATA%\bluetti-watcher` (`bin\`, `config.json`, `station.db`, `service.log`), the scheduled
task `BluettiWatcher` (your account, not elevated), the wake task (off until it is needed) and the `Bluetti Watcher`
shortcuts on the Desktop and in the Start menu. The service uses the SQLite built into Windows (`winsqlite3.dll`), 3.24.0
or later; with an older one it does not start and `service.log` names the version found.

**The admin broker.** Power-mode actions that need administrator rights (services, scheduled tasks, the NVIDIA power limit
and profiles) go through a SYSTEM task that does only what its allow list names. Setup does not install it, and without it
only those actions report that they need it. To add it, extract the zip of the version you have installed and run, in
PowerShell 7 opened as administrator:

```powershell
pwsh -NoProfile -File install.ps1 -Broker -Apply
```

</details>

## Using it

- **Dashboard**: the `Bluetti Watcher` shortcut, or `http://127.0.0.1:18940/`. The switch in the header picks Auto or a
  mode. The Power modes panel says what each mode does in plain words and edits modes, their actions and the Auto
  rules. The Settings card turns hibernation and notifications on or off, sends a test notification and holds the battery
  capacity and the outage schedule's address.
- **Tray icon**: the charge as digits over a bar, green on mains, amber on battery, grey with no fresh reading. The
  tooltip gives the watts, the mode and the time left; a click opens Auto, every mode, "Open panel" and "Exit tray"
  (hides the icon until the service restarts; the service keeps running).
- **Notifications**: Windows toasts for mains lost and back, a mode the program switched on its own (an Auto rule, a
  dropped choice; a mode you pick yourself shows none), low battery, failed actions, an admin broker older than the
  service, station faults, warnings and over-temperature, and program updates. "Notifications" on the Settings card
  turns them all off; "Set up" beside it switches each group; the same switches live in
  [`notifications.json`](docs/configuration.md#notifications-notificationsjson). No icon (`"tray": false` or
  `--no-tray`) means no notifications.
- **Flag file** `%ProgramData%\BluettiWatcher\power-mode.json`: the current mode and battery level for other programs
  ([power-mode/README.md](power-mode/README.md)).
- **Command line**: `BluettiWatcher.exe --help`, `--version`, `power-mode status`
  ([all commands](docs/configuration.md#command-line)).

<p align="center">
  <a href="docs/demos/cli.mp4"><img src="docs/demos/cli.webp" alt="BluettiWatcher.exe --help, power-mode status and --version in PowerShell" width="820"></a>
</p>

| Ukrainian, desktop | English, phone |
|---|---|
| <img src="docs/media/screen-uk.png" alt="The dashboard in Ukrainian on a desktop, four hours into a cut" width="560"> | <img src="docs/media/screen-mobile.png" alt="The dashboard in English on a phone" width="220"> |

## Power modes

A power mode is a named list of actions applied to this PC. Normal, Eco and Max are built in; add your own on the page
or through the [API](docs/api.md#power-modes-modesengine--v2). **Auto** picks a mode by rules checked in order: mains
off or on for some time, battery under a level, a planned outage within some minutes, a time window. A mode you pick by
hand holds until you choose Auto again.

The actions a mode can hold:

- the power plan, the processor's maximum state and boost, the display-off timeout;
- the display refresh rate and brightness;
- the NVIDIA GPU power limit and driver profile;
- services and scheduled tasks;
- apps and Phone Link closed;
- a command pair from `config.json` (for example pause a backup on entering, resume it on leaving);
- the RGB lighting off through [OpenRGB](https://openrgb.org/), a profile of your choice back on leaving.

The GPU limit and profile, services, scheduled tasks that refuse the user and elevated apps go through the admin broker,
which acts only on what its allow list names (`BluettiWatcher.exe --broker-allow`, elevated).

Every change is journaled and undone when the mode is left, unless you changed that setting by hand in the meantime:
then it stays as you set it. Closed apps stay closed. The built-in Normal sets the Balanced plan, Eco the Power saver
plan with the other actions listed and switched off, Max the High performance plan. A saved mode is never rewritten by
an update. `"modes": { "engine": "legacy" }` keeps the older fixed eco
([configuration.md](docs/configuration.md#power-mode-and-actions)).

## Supported stations

| Family | Models | Over Bluetooth |
|---|---|---|
| IoT V1 | AC200PL (tested), AC200L, AC200M, AC300, AC500, EB3A, EP500, EP500P | yes |
| IoT V2 | AC2A, AC2P, AC50B, AC60, AC60P, AC70, AC70P, AC180, AC180T, AC180P, AP300, EL10, EL30V2, EL100V2, Handsfree 1, PR30V2, PR100V2 | yes |
| IoT V2, battery level only | EP600, EP760, EP800, EP2000 | no: Bluetooth cannot tell mains from battery there, the cloud fallback reads them |

The setup card picks the model from the station's name and asks when the name does not tell it; `type` in `config.json`
sets it by hand. Only the AC200PL is tested on hardware. A station that encrypts its
Bluetooth link is detected (`/api/health` shows `bluetoothEncrypted: true`), not connected to again until the service
restarts, and read through the cloud fallback if it is on. Register maps: [docs/bluetti-protocol.md](docs/bluetti-protocol.md).
A report helps: [station support](https://github.com/vitaliy-shatskiy/bluetti-watcher/issues/new?template=station_support.yml).

## Optional modules

- **Reading sources**: the Reading source card has one switch per source, Bluetooth and the BLUETTI cloud (unofficial,
  read only). With both on, the cloud answers when Bluetooth does not, and gaps in the history are filled from the
  cloud's 5-minute history. Sign in on the page or once with `BluettiWatcher.exe --cloud-login`. With every source off
  the service runs without a station: no polling, no battery alarms, no automatic eco or hibernation; the outage
  schedule and a mode picked by hand still work. The cloud may stop working if BLUETTI changes its API.
  [Details](docs/design.md#4-cloud-fallback).
- **Outage schedule** (off by default): the next planned outage and today's and tomorrow's outage hours for your
  queue beside what really happened, the last 30 days of planned outages as striped bands on the battery chart. During
  a cut the card says until when the battery lasts and how much charge is left when mains returns. Turn it on with
  `"dtekWatcher": { "enabled": true, "queues": ["GPV1.1"] }`, or save a schedule address on the Settings card, under
  More settings (a schedule with several queues needs `queues` too). Two formats are read: the DTEK dataset (Kyiv
  region, the default) and a list of days per queue (for example Prykarpattiaoblenergo).
  [Details](docs/design.md#11-dtek-module-planned-outages-kyiv-region).
- **Wake during a cut** (off by default): a PC hibernated in a cut wakes every `wakeEveryMinutes` to check whether mains
  is back; never near an empty battery. Run the check below once before turning it on.
  [Details](docs/design.md#8-wake-during-a-cut).
- **Claude Code integration**: `BluettiWatcher.exe hook` tells each Claude Code session the power mode and battery level,
  so it saves work and avoids heavy jobs during a cut. [integrations/claude-code](integrations/claude-code/README.md).

<details>
<summary>Wake check: run once before setting <code>wakeEveryMinutes</code></summary>

From a normal (not elevated) PowerShell after the install:

```powershell
$t = Get-ScheduledTask -TaskName BluettiWatcherWake; $t.Triggers[0].StartBoundary = (Get-Date).AddMinutes(4).ToString('s'); $t.Triggers[0].Enabled = $true; $t.Settings.Enabled = $true; Set-ScheduledTask -InputObject $t | Out-Null; powercfg /waketimers; shutdown /h
```

`powercfg /waketimers` must list the task before the PC goes down, and the PC must come back by itself about 4 minutes
later (`powercfg /lastwake` names the source; `Disable-ScheduledTask -TaskName BluettiWatcherWake` turns it off). If it
does not wake, RTC wake from hibernation is off in the firmware or "Allow wake timers" is off in the power plan. If it
does: set `"wakeEveryMinutes": 45` in `config.json` and restart the task.

</details>

## Safety and privacy

- **Read only toward the station.** The Bluetooth reader builds one kind of request, a Modbus read (function 0x03), and
  writes nothing but that request and its notification subscription. The cloud client has no control call.
- **Local only.** The HTTP API listens on `127.0.0.1` and refuses any `Host` other than `127.0.0.1:<port>` or
  `localhost:<port>`. Every write route needs the header `X-Station: 1` and no foreign `Origin`, which other web
  pages cannot send ([api.md](docs/api.md#request-rules)).
- **Off switches.** "Hibernate at 5%" (the row names your level) on the Settings card stops hibernation. `--dry-run` or
  `"dryRun": true` is the test mode: every command, mode action and hibernation is logged instead of run, and nothing the
  program decided is kept for a later real run. Readings, cloud history, learned values, the outage schedule and the
  settings you change on the page outside Power modes and the hibernate row are still saved.
- **The update check** is the only request the service makes on its own: once a day it downloads one small file from the
  latest release on `github.com`, anonymously, with nothing about you or the station in the request. An update itself
  comes from there too. `"updateCheck": false` in `config.json` turns the check off, and the Update button with it.
- **Nothing else leaves the PC** unless you turn on a module:
  - Cloud fallback: `sso.bluettipower.com` (sign-in, token refresh) and `gw.bluettipower.com` (device list, live state,
    at most 40 history reads a day). The token stays in the data directory and is never logged.
  - Outage schedule: the public dataset on `raw.githubusercontent.com`, or the schedule address you set; with
    `"site": true` also the distributor's website, subject to its terms, which gets your address only if you set `city`,
    `street` and `house`.

Reporting a vulnerability: [SECURITY.md](SECURITY.md).

## FAQ

<details>
<summary><b>Windows warns about the download. Is it safe?</b></summary>

Windows warns about every program without a paid signing certificate. Download it only from
[this repository's releases](https://github.com/vitaliy-shatskiy/bluetti-watcher/releases/latest); to be sure of the file,
compare `(Get-FileHash <file>).Hash` with the `.sha256` beside it. Then **More info** → **Run anyway**.

</details>

<details>
<summary><b>Setup does not finish.</b></summary>

It usually takes less than a minute, and the installation ends by itself after 4 minutes and says why. When Setup stands
still for longer, an antivirus may be holding the program: answer its question if it asks one, or end `BluettiWatcher.exe`
in the Task Manager. Then start Setup again; it also puts right an installation that was cut off.

</details>

<details>
<summary><b>The page says that a new version cannot be installed from here.</b></summary>

The line under the version names the reason; it is checked again within an hour.

- **The program may not change its own task:** an older release registered the task from an elevated PowerShell. Download
  Setup of the new version, right-click it, choose **Run as administrator** and install once; later updates work from the
  page.
- **PowerShell 7 is missing**, or **Windows does not allow scripts:** only version 2.2.0 needs them. Run Setup of the new
  version instead.
- **An installation failed:** `update.log` in `%LOCALAPPDATA%\bluetti-watcher` holds the installer's output.

</details>

<details>
<summary><b>Does it change any setting on the station?</b></summary>

No. Bluetooth sends only read requests and the cloud client has no control call.

</details>

<details>
<summary><b>Bluetooth does not answer.</b></summary>

Keep the station in range and close the BLUETTI app on your phone, which may hold the connection. `service.log` names
the first miss, the turn to "station silent", every 15th miss after it, and the step a slow open hung in. The cloud
fallback covers the gaps.

</details>

<details>
<summary><b>How do I stop a hibernation right now?</b></summary>

Switch off "Hibernate at 5%" (the row names your level) on the Settings card; it applies at once. With the legacy
engine, create an empty file `no-hibernate` in `%LOCALAPPDATA%\bluetti-watcher` instead.

</details>

<details>
<summary><b>Task Manager shows the service at almost no memory. Is that real?</b></summary>

Partly. After each poll the service hands its pages back to Windows (`trimWorkingSet`, on by default), so the "Memory"
column (private working set) stays small; the committed memory does not change and the pages come back at the next
poll. `"trimWorkingSet": false` turns it off.

</details>

<details>
<summary><b>Other brands (EcoFlow, Jackery, ...)?</b></summary>

No. The reader speaks the BLUETTI protocol only.

</details>

## Configuration

`%LOCALAPPDATA%\bluetti-watcher\config.json`; no key is required, the station is picked on the page. Every key and its
default: [docs/configuration.md](docs/configuration.md). The HTTP API: [docs/api.md](docs/api.md). Restart the task
after an edit:

```powershell
Stop-ScheduledTask BluettiWatcher; Start-ScheduledTask BluettiWatcher
```

## Update and uninstall

When a new release is out, a notification says so once and the Settings card shows its version with an **Update** button.
The button downloads the release, checks its signature and installs it; the service stops for some seconds and the page
comes back with the new version. Your settings, the history and the cloud token stay. What changed:
[CHANGELOG.md](CHANGELOG.md).

- **It needs** the mains: during a power cut nothing is installed.
- **Automatic updates**, a switch on the same card, is off at first. When on, a release installs itself 24 hours after it
  was signed, once the mains is on and no planned outage is within 30 minutes. A version that failed or was
  cut off waits for the button.
- **When an update fails**, the previous version runs again and the card says why. After a power loss half-way, a working
  version runs within 10 minutes of your next sign-in to Windows, with nothing to do by hand.
- **The admin broker** runs its own copy of the exe. When that copy is older, the card shows **Update the helper**; it
  raises the Windows administrator prompt, which may only blink in the taskbar. After an install by hand it works only
  while your version is the latest release.
- **By hand**: download Setup of the new version and run it; it updates what is installed. That is the way from a version
  before 2.2.0, which has no button. From 2.2.0 both ways work; its button still needs PowerShell 7.

If the button is not there or an update does not start, see the [FAQ](#faq).

**Uninstall:** Windows Settings → Apps → Installed apps → Bluetti Watcher → Uninstall. What a power mode changed is put back
first. It asks whether to delete your settings and the history too; if you keep them, they stay in
`%LOCALAPPDATA%\bluetti-watcher` and a new installation finds them.

Bluetti Watcher is not in the list when Setup never ran on this PC, for example after an update by the button from 2.2.0: run
Setup once, then uninstall.

<details>
<summary>Uninstall from a terminal, and the admin broker</summary>

In the folder of an extracted release:

```powershell
.\bin\BluettiWatcher.exe --uninstall                # the settings and the history stay
.\bin\BluettiWatcher.exe --uninstall --delete-data  # they go too
```

Only an administrator can remove the admin broker and the old GPU tasks. If you installed them, in an elevated PowerShell:

```powershell
Unregister-ScheduledTask -TaskName BluettiWatcherBroker -Confirm:$false -ErrorAction SilentlyContinue
Get-ScheduledTask -TaskName 'BluettiWatcherEco*' -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false
Remove-Item -Recurse "$env:ProgramFiles\BluettiWatcher", "$env:ProgramData\BluettiWatcherBroker" -ErrorAction SilentlyContinue
```

</details>

## Build from source

```powershell
git clone https://github.com/vitaliy-shatskiy/bluetti-watcher.git
cd bluetti-watcher
pwsh -NoProfile -File install.ps1 -Apply   # publishes NativeAOT, then installs
```

Needs PowerShell 7, the .NET SDK named in `global.json` and, for NativeAOT, the MSVC linker (Visual Studio Build Tools, "Desktop
development with C++"); `-Fallback` builds a trimmed single-file exe without it. Tests and development:
[CONTRIBUTING.md](CONTRIBUTING.md).

---

[Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) · [Changelog](CHANGELOG.md)

MIT, see [LICENSE](LICENSE). Not affiliated with or endorsed by BLUETTI.
