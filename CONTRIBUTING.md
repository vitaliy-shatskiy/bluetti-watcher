# Contributing

Requirements: Windows, the .NET SDK `global.json` names (11.0.100, patch roll-forward), PowerShell 7. A NativeAOT
publish also needs the MSVC linker (Visual Studio C++ build tools).

## Build and run

```powershell
dotnet build bluetti-watcher.slnx
pwsh -NoProfile -File tools/publish.ps1 -Out C:\bw-out          # NativeAOT; -Fallback = trimmed self-contained single file, no MSVC linker
C:\bw-out\BluettiWatcher.exe --dry-run --data-dir C:\bw-data --port 18941 --flag $env:TEMP\power-mode-dev.json
```

- `publish.ps1` writes `publish.log` beside the output. Exit 0 published, 1 failed (last log lines printed), 2 could
  not run.
- `--dry-run` decides and logs (`dry run, would ...`); it runs no command, mode action or hibernation. With no `mac` in
  the data directory's `config.json` the page's setup card finds the station. A separate `--port`, `--flag` and
  `--data-dir` keep a dev run off an installed service's page, flag and data.

## Tests

```powershell
dotnet test --solution bluetti-watcher.slnx -c Release
$env:PM_SWITCH_ENTRY = 'script'; dotnet test --solution bluetti-watcher.slnx -c Release --no-build --filter FullyQualifiedName~BluettiWatcher.Tests.PowerModeScript
Get-ChildItem tools -Filter 'test-*.ps1' | ForEach-Object { pwsh -NoProfile -File $_.FullName }
```

| Test | What it covers |
|---|---|
| `dotnet test` | xUnit.net v3 on Microsoft.Testing.Platform. The solution goes through `--solution`, a project through `--project`. |
| `PM_SWITCH_ENTRY=script` | The power-mode tests again, every call through `power-mode/*.ps1` ([power-mode README](power-mode/README.md#tests)). |
| `tools/test-install.ps1` | `install.ps1` against temp data directories and a stand-in exe, and the admin broker's installation on fakes. |
| `tools/test-release.ps1` | `tools/release.ps1` against throwaway repositories and a fake `gh`, and what `tools/package.ps1` refuses, and the hand-over between the jobs of `release.yml`; offline. |
| `tools/test-setup.ps1` | The built Setup.exe and zip: install, upgrade, a refused downgrade, a taken port, a cut installation, uninstall. It installs for real, so it runs in CI only and refuses anywhere else (exit 2). |
| `tools/test-setup-script.ps1` | `installer/setup.iss`: its texts and its code; needs Inno Setup 6.7. |
| `tools/test-update-sign.ps1` | `tools/update-sign.ps1` with throwaway keys: `update.json`, the key against `UpdateKeys.cs`, the zip's files against a commit; offline. |


The pwsh tests exit 0 when every case passed, 1 when one failed, 2 when they could not run. No test touches the
station, the installed service or its scheduled tasks; `WindowsScheduledTasksTests` registers tasks of its own,
`BluettiWatcherTest-<guid>`, whose action only waits, and deletes them. CI (`.github/workflows/ci.yml`) runs all three lines on
every push to main and every pull request, except changes to documentation only. `test-setup.ps1` has a job of its own: on a
pull request that changes a file of the installation, on a run by hand, and in `release.yml`.

A subset:

```powershell
dotnet test --solution bluetti-watcher.slnx -c Release --filter "FullyQualifiedName~CloudReaderTests"
dotnet test --solution bluetti-watcher.slnx -c Release --filter-class "*.CloudReaderTests"
```

`dotnet test --project tests/BluettiWatcher.Tests --help` lists the other filters. A filter that matches nothing exits
8. `--filter-not-trait "Category=Integration"` leaves out the manual-eco and hook tests that start processes or listen on
a port.

`tools/bench.ps1` measures the exe's footprint (startup, memory, threads, idle CPU, API latency, response and file
sizes) against its budgets, on a test port with scratch data. Run it on a quiet machine; it is not part of CI.

## Adding a reading source

A reading source (another battery, a local API) is code in this repository: the exe is NativeAOT and loads no plugins.

1. Write an `IStationReader` (`src/BluettiWatcher/Io/IStationReader.cs`): one read only, `null` when the source does not
   answer. Read only: no write or control call, as the station and the cloud.
2. Add one `SourceModule` (`src/BluettiWatcher/Io/SourceModule.cs`) to `SourceModule.List`, the one list Program.cs
   builds: a lower-case id (the switch's and the reading's name), its place in the polling order, its switch (a
   `StationConfig` value when the page saved no switches) and its `SourceModule.Problem` (code and text; null when it
   can poll).
   `FallbackReader` walks the enabled modules with no problem in that order; `GET /api/reading-sources` and the page's
   switch list it from the same list.
3. Copy the tests: `SourceModulesTests` (the list and the fallback's answers), `SourceSwitchApiTests` (the switch saved
   and applied at the next poll) and `NoStationModeTests` (every source off).
4. Name the source in [docs/design.md](docs/design.md) §4 and its problem codes in [docs/api.md](docs/api.md).

## Style

- `Directory.Build.props` turns on every analyzer and code style in the build and treats warnings as errors;
  `.editorconfig` holds the settings. A clean `dotnet build` is the style check.
- Comments state a rule or a reason, never the history of the code.
- The station stays read only: no change may add a write or control path to the station or the cloud.
- A behaviour change updates [docs/design.md](docs/design.md); a new key or field updates
  [docs/configuration.md](docs/configuration.md) or [docs/api.md](docs/api.md); a register change updates
  [docs/bluetti-protocol.md](docs/bluetti-protocol.md).
- A change to the quick start or the reaction table updates both `README.md` and `README.uk.md`.
- A feature added, renamed or altered updates its row in [docs/features.md](docs/features.md).
- A user-visible change gets a line under `## [Unreleased]` in `CHANGELOG.md`.
- README images are made by scripts: [docs/media/README.md](docs/media/README.md).

## Pull requests

One change per pull request, with tests for the behaviour it adds or fixes and all tests green. Fill in the template:
what changed, the commands you ran and their result. A hardware-dependent change (Bluetooth, hibernation, wake timers)
names the station and the Windows version it was tried on.

## Releasing

A release is the tag `vX.Y.Z` on main; `.github/workflows/release.yml` builds, packages and tests it in one job, then attests
and publishes the files in a second one. Only that one may publish, and it runs no code of the repository.
`tools/release.ps1` then signs its `update.json` on the maintainer's PC. Until that is uploaded, no installed service is
offered the release ([design.md](docs/design.md#18-self-update)).

```powershell
pwsh -NoProfile -File tools/release.ps1            # dry run: every check, then what -Push would do; changes nothing
pwsh -NoProfile -File tools/release.ps1 -Push      # tag, push the tag, watch release.yml, verify and sign the release
pwsh -NoProfile -File tools/release.ps1 -SignOnly  # verify and sign the release of a tag that exists already
```

Checks: on main, a clean tree (untracked files count), HEAD equal to origin/main after a fetch, a `## [X.Y.Z] -
YYYY-MM-DD` section in `CHANGELOG.md` for the `<Version>` of `src/BluettiWatcher/BluettiWatcher.csproj` (that section
is the release notes), no tag `vX.Y.Z` here or on origin, and the newest CI run of HEAD on main passed (`-Push` waits for one
that still runs; a red, cancelled or missing one stops the release). `-Push` then pushes an annotated tag, watches the run
(`gh run watch`) and, in this order:

1. downloads the zip and Setup.exe with the `.sha256` of each and compares the hashes;
2. verifies the GitHub build attestation of both: this repository, `release.yml`, the tag and its commit; and that the file
   version of Setup.exe is the release's;
3. unpacks the zip and compares its scripts with the tagged commit's;
4. runs its `bin\BluettiWatcher.exe --install --dry-run`; nothing of the release runs before this;
5. signs `update.json` and uploads it to the release.

`-SignOnly` does these five steps for the tag of the csproj's version, when the run or a later step failed. It wants a
clean tree at that commit (`git switch --detach vX.Y.Z`) and is safe to repeat.

All need `gh`, signed in; `-Push` and `-SignOnly` also the private key in the environment variable `BLUETTI_UPDATE_KEY` (PKCS#8 as base64), set
for that one run from a secret store; never write it to a file or type it into a command. Without a usable key `-Push`
stops before it tags. Exit 0 passed, 1 a check failed, 2 could not run.

Before a release that changes the update, do one real update by the button on your own PC:

```powershell
pwsh -NoProfile -File tools/update-trial.ps1                 # two trial builds, packed and signed; nothing is installed
pwsh -NoProfile -File tools/update-trial.ps1 -Apply -Broker  # elevated: installs the lower one, then waits for both buttons
```

The trial builds trust a throwaway key and ask only `127.0.0.1`. `-Apply` replaces the installed service and its admin
broker; the offer comes 5 minutes after the service's start. The PC runs a trial build afterwards: install a release over
it. Exit 0 updated (without `-Apply`: built), 1 failed or nobody pressed in time, 2 could not run.

### The signing keys

The exe trusts two public keys, the constants `Current` and `Spare` of `src/BluettiWatcher/Update/UpdateKeys.cs`. They stay
plain string literals, as `release.ps1` reads them from the source; an empty one verifies nothing.

```powershell
pwsh -NoProfile -File tools/update-sign.ps1 -NewKey   # prints the public key, puts the private one on the clipboard
```

- The private key is shown and saved nowhere else: store it at once, then copy something else. Run it twice for the two
  pairs, and keep the spare's private key in another place than the first.
- To check a stored key, run the dry run of `release.ps1` with it in `BLUETTI_UPDATE_KEY`: it names the constant.
- To replace a key, sign the release that carries the new public key with a key the installed versions know. A version
  that knows neither key refuses the release and has to be updated by hand.
