<#
install.ps1 - Bluetti Watcher from a terminal; most users run Setup.exe instead. The installation itself is the exe's
(bin\BluettiWatcher.exe --install, src/BluettiWatcher/Install/Installer.cs); this script passes its switches on and adds the
admin broker of the power modes. DRY RUN by default: prints every step and changes nothing.

  pwsh -NoProfile -File install.ps1 [-Mac AA:BB:CC:DD:EE:FF -CapacityWh <Wh>] [-Port <n>]          dry run: what would happen, and what blocks it
  pwsh -NoProfile -File install.ps1 [-Mac AA:BB:CC:DD:EE:FF -CapacityWh <Wh>] [-Port <n>] -Apply   do it
  pwsh -NoProfile -File install.ps1 -RemoveWake [-Apply]    only the wake task: removed
  pwsh -NoProfile -File install.ps1 -Broker [-Apply]        only the admin broker (elevated; from a release, after its install)
  pwsh -NoProfile -File install.ps1 -Unattended [-Apply]    only the shortcuts that exist are written, no admin broker
  pwsh -NoProfile -File install.ps1 -Repair [-Apply]        an installation that was cut: nothing new is swapped in

-Mac and -CapacityWh go into config.json only when there is none: an existing one is never changed, and the page sets both.
Without -Port the installed port is kept (18940 on a first installation).

From a release folder (bin\BluettiWatcher.exe beside this script) its exe installs itself. From a source checkout (src\
beside it) -Apply publishes the exe into a temp folder first (tools/publish.ps1; -Fallback = trimmed self-contained single
file instead of NativeAOT) and runs that one; it needs the .NET SDK and, for NativeAOT, the MSVC linker.

The admin broker (tools/broker-task.ps1) is the elevated part: -Apply in an elevated shell installs it after the service;
-Apply in a shell that is not elevated names the step, install.ps1 -Broker -Apply in an elevated shell (the service never
needs elevation). The broker:
%ProgramFiles%\BluettiWatcher\broker owned by Administrators (the user reads it) with a copy of the installed exe in its
bin\ (SYSTEM never runs the copy in the user's bin) and policy.json when there is none (nothing allowed; the user is the
one the service task runs as; BluettiWatcher.exe --broker-allow adds services, tasks, profiles, elevated); the copy only
when its SHA-256 is the one this elevated run took itself (the release's exe, or the exe this run published; never a
value read from a file the user can write). It protects the exe from the moment this run hashes it: the release folder
or checkout this run executes is trusted as it stands then. -Broker from a checkout is refused (run install.ps1 -Apply
elevated instead);
%ProgramData%\BluettiWatcherBroker for the requests (the user may only add request files); refused when an ancestor of
either lets the user rename or re-permission it; a pre-release broker in %ProgramData%\BluettiWatcher\broker is carried
out and removed; and the task
"BluettiWatcherBroker": SYSTEM, no trigger, started on demand by the service. Once the broker is registered, the old GPU
cap tasks "<prefix>GpuCap" and "<prefix>GpuRestore" (config powerMode.taskPrefix, default BluettiWatcherEco; power-mode.ps1
gpu-task install) are removed: the broker's GPU limit replaces them. A failed registration keeps them.

Exit: the exe's (src/BluettiWatcher/Install/InstallExit.cs): 0 done (or the dry run found nothing in the way) · 1 a step
failed, or the dry run found something in the way · 2 could not run, nothing was changed · 5 a newer version is installed
(the exe's --allow-downgrade installs the older one). -Unattended also: 3 the new version did not answer the health check,
4 another step failed after the swap. A failed broker step is 1.
#>
[CmdletBinding()]
param(
    [switch] $Apply,
    [switch] $Fallback,
    [switch] $RemoveWake,
    [switch] $Broker,
    [switch] $Unattended,
    [switch] $Repair,
    [string] $Mac = '',
    [int] $CapacityWh = 0,
    [ValidateRange(1, 65535)][int] $Port = 18940
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false   # the exe's exit code is the answer
if ($PSVersionTable.PSVersion.Major -lt 7) { Write-Output 'install: COULD NOT RUN: needs PowerShell 7 (pwsh)'; exit 2 }
$repo = $PSScriptRoot
. (Join-Path $repo 'tools\broker-task.ps1')
$root = Join-Path $env:LOCALAPPDATA 'bluetti-watcher'
$exe = Join-Path $root 'bin\BluettiWatcher.exe'
$config = Join-Path $root 'config.json'
$task = 'BluettiWatcher'
# A release zip carries the exe; a checkout carries the source.
$releaseBin = Join-Path $repo 'bin'
$fromRelease = (Test-Path -LiteralPath (Join-Path $releaseBin 'BluettiWatcher.exe')) -and -not (Test-Path -LiteralPath (Join-Path $repo 'src'))

function Step([string] $text) { Write-Output "$(if ($Apply) { 'do ' } else { 'would' })  $text" }
# The admin broker (tools/broker-task.ps1): the elevated part, after the service is installed.
$brokerRoot = Get-WatcherBrokerRoot
$brokerExchange = Get-WatcherBrokerExchange
$oldBrokerRoot = Get-WatcherOldBrokerRoot
$elevated = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$gpuTaskPrefix = Get-WatcherPowerModeTaskPrefix $config
function Write-BrokerSteps([string] $Prefix = '') {
    Get-WatcherBrokerSteps -Root $brokerRoot -Exchange $brokerExchange -OldRoot $oldBrokerRoot -SourceExe $exe -User "the service's user" | ForEach-Object { Step "$Prefix$_" }
    Get-WatcherOldGpuTaskSteps -Prefix $gpuTaskPrefix | ForEach-Object { Step "$Prefix$_" }
}

# ---- the admin broker alone
if ($Broker) {
    $brokerProblems = @()
    if (-not (Test-Path -LiteralPath $exe)) { $brokerProblems += "no installed $exe to copy: run install.ps1 -Apply first" }
    # The SHA-256 the copy must have: the release's own exe beside this script, never the installed one alone (the user can
    # change it). A checkout has no such exe: its elevated install.ps1 -Apply builds and hashes it in the same run.
    $brokerSha = ''
    if (-not $fromRelease) { $brokerProblems += "from a source checkout the installed $exe cannot be verified (the user can change it): run install.ps1 -Apply in an elevated shell, which builds the exe and installs the broker in one run" }
    else {
        try { $brokerSha = Get-WatcherExeSha256 (Join-Path $releaseBin 'BluettiWatcher.exe') } catch { $brokerProblems += "the release's exe cannot be hashed: $($_.Exception.Message)" }
        if ($brokerSha -and (Test-Path -LiteralPath $exe) -and (Get-WatcherExeSha256 $exe) -cne $brokerSha) { $brokerProblems += "the installed $exe is not this release's exe (changed since, or installed from another release): run install.ps1 -Apply from this release first" }
    }
    if ($Apply -and -not $elevated) { $brokerProblems += 'the broker is a SYSTEM task: run install.ps1 -Broker -Apply in an elevated shell' }
    # The broker takes the requests of the user the service runs as, never of the elevated caller (another admin account).
    $sid = if ($Apply) { Get-WatcherServiceUserSid -TaskName $task } else { $null }
    if ($Apply -and -not $sid) { $brokerProblems += "the user the task '$task' runs as cannot be read: run install.ps1 -Apply first" }
    Write-BrokerSteps
    if ($brokerProblems) { $brokerProblems | ForEach-Object { Write-Output "blocked: $_" }; exit $(if ($Apply) { 2 } else { 1 }) }
    if (-not $Apply) { Write-Output 'dry run: nothing changed.'; exit 0 }
    $done = Complete-WatcherBroker -Root $brokerRoot -Exchange $brokerExchange -OldRoot $oldBrokerRoot -SourceExe $exe -Sid $sid -Prefix $gpuTaskPrefix -Sha256 $brokerSha
    Write-Output "install: $($done.text)"
    exit $(if ($done.ok) { 0 } else { 1 })
}

# ---- the wake task alone: the exe removes it, and only when it is the one it registered
if ($RemoveWake) {
    $with = if ($fromRelease) { Join-Path $releaseBin 'BluettiWatcher.exe' } else { $exe }
    Step "remove the wake task (wakeTaskName in config.json, default BluettiWatcherWake); Bluetti Watcher then wakes nothing; set wakeEveryMinutes to 0 too"
    if (-not (Test-Path -LiteralPath $with)) { Write-Output "blocked: there is no $with to remove it with"; exit $(if ($Apply) { 2 } else { 1 }) }
    if (-not $Apply) { Write-Output 'dry run: nothing changed.'; exit 0 }
    & $with --uninstall --wake-only
    exit $LASTEXITCODE
}

# The fresh config.json: the keys that were given; every other one keeps its default (docs/configuration.md).
function New-WatcherConfigText([string] $Address, [int] $Capacity) {
    $keys = @()
    if ($Address) { $keys += "  `"mac`": `"$Address`"" }
    if ($Capacity -gt 0) { $keys += "  `"capacityWh`": $Capacity" }
    $lines = @('{', '  // Every key and its default: docs/configuration.md. The service reads this file at start.')
    if (-not $Address) { $lines += '  // "mac": "AA:BB:CC:DD:EE:FF" - or find the station on the page (http://127.0.0.1:<port>/, the setup card)' }
    if ($Capacity -le 0) { $lines += '  // "capacityWh": 1024 - optional; known models use their built-in capacity, or set it on the page' }
    if ($keys) { $lines += $keys -join ",`n" }
    ($lines + '}') -join "`n"
}

# ---- what the exe cannot know: the two values of a new config.json, and how a checkout is built
$problems = @()
$given = @($(if ($Mac) { '-Mac' }), $(if ($PSBoundParameters.ContainsKey('CapacityWh')) { '-CapacityWh' }) | Where-Object { $_ })
$newConfig = $false
if ($given -and (Test-Path -LiteralPath $config)) { Write-Output "$config stays as it is ($($given -join ' and ') $(if ($given.Count -gt 1) { 'are' } else { 'is' }) for a new one only; the page sets the station and its capacity)" }
elseif ($given) {
    $Mac = $Mac.Trim()
    if ($Mac -and $Mac -notmatch '^[0-9A-Fa-f]{2}(:[0-9A-Fa-f]{2}){5}$') { $problems += "-Mac is not a Bluetooth address: $Mac" }
    if ($PSBoundParameters.ContainsKey('CapacityWh') -and $CapacityWh -le 0) { $problems += "-CapacityWh must be a positive number of Wh: $CapacityWh" }
    $newConfig = $true
    Step "write $config with $(@($(if ($Mac) { "mac $Mac" }), $(if ($CapacityWh -gt 0) { "capacityWh $CapacityWh" }) | Where-Object { $_ }) -join ' and ')"
}
if (-not $fromRelease) {
    if (-not (Test-Path -LiteralPath (Join-Path $repo 'src\BluettiWatcher\BluettiWatcher.csproj'))) { $problems += "neither $releaseBin\BluettiWatcher.exe (a release) nor src\ (a checkout) beside install.ps1" }
    elseif (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { $problems += 'no dotnet on PATH (a source install publishes the exe; a release needs none)' }
    Step "publish the exe ($(if ($Fallback) { 'trimmed self-contained single file' } else { 'NativeAOT' })) into a temp folder and run its --install"
}
$problems | ForEach-Object { Write-Output "blocked: $_" }
if ($problems -and $Apply) { exit 2 }

$pass = @('--install') + @(
    if ($Repair) { '--repair' } elseif ($Unattended) { '--unattended' }
    if ($PSBoundParameters.ContainsKey('Port')) { '--port', "$Port" }
    if (-not $Apply) { '--dry-run' }
)
if (-not $Apply) {
    $code = 0
    if ($fromRelease) { & (Join-Path $releaseBin 'BluettiWatcher.exe') @pass; $code = $LASTEXITCODE }
    if (-not $Unattended -and -not $Repair) {
        Write-Output 'elevated part (the admin broker, power modes): runs after the service when this shell is elevated, else afterwards: install.ps1 -Broker -Apply in an elevated shell'
        Write-BrokerSteps 'elevated: '
    }
    Write-Output 'dry run: nothing changed. Run with -Apply to install.'
    exit $(if ($code) { $code } elseif ($problems) { 1 } else { 0 })
}

$built = $null
try {
    $from = $releaseBin
    if (-not $fromRelease) {
        $built = Join-Path ([IO.Path]::GetTempPath()) ('bluetti-watcher-' + [Guid]::NewGuid().ToString('N'))
        $from = Join-Path $built 'bin'
        $build = @{ Out = $from }
        if ($Fallback) { $build.Fallback = $true }
        & pwsh -NoProfile -NonInteractive -File (Join-Path $repo 'tools\publish.ps1') @build
        if ($LASTEXITCODE) { Write-Output 'install: the publish failed; the installed version was not touched'; exit 1 }
        $null = New-Item -ItemType Directory -Path (Join-Path $built 'power-mode')
        Copy-Item -Path (Join-Path $repo 'power-mode\*.ps1') -Destination (Join-Path $built 'power-mode')
    }
    $source = Join-Path $from 'BluettiWatcher.exe'
    # The SHA-256 the broker's copy must have, taken by this run before anything else uses the exe.
    $brokerSha = Get-WatcherExeSha256 $source
    if ($newConfig) {
        $null = New-Item -ItemType Directory -Force -Path $root
        [IO.File]::WriteAllText($config, (New-WatcherConfigText $Mac $CapacityWh) + "`n", [Text.UTF8Encoding]::new($false))
    }
    & $source @pass
    $code = $LASTEXITCODE
    if ($code) {
        # Nothing was installed: another -Mac must count the next time.
        if ($newConfig -and $code -in 2, 5) { [IO.File]::Delete($config) }
        exit $code
    }
    if ($Unattended -or $Repair) { exit 0 }
    $sid = if ($elevated) { Get-WatcherServiceUserSid -TaskName $task } else { $null }
    $brokerStep = Invoke-WatcherBrokerStep -Elevated $elevated -Root $brokerRoot -Exchange $brokerExchange -OldRoot $oldBrokerRoot -SourceExe $exe -Sid $sid -Prefix $gpuTaskPrefix -Sha256 $brokerSha
    Write-Output "install: $($brokerStep.text)"
    exit $(if ($brokerStep.ok) { 0 } else { 1 })
}
catch { Write-Output "install: COULD NOT RUN: $($_.Exception.Message)"; exit 2 }
finally { if ($built) { try { [IO.Directory]::Delete($built, $true) } catch { Write-Output "install: $built was not removed ($($_.Exception.InnerException.Message)): delete it by hand" } } }
