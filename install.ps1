<#
install.ps1 - install Bluetti Watcher for the current user. DRY RUN by default: prints every step and changes nothing.

  pwsh -NoProfile -File install.ps1 [-Mac AA:BB:CC:DD:EE:FF -CapacityWh <Wh>]          dry run: what would happen, and what blocks it
  pwsh -NoProfile -File install.ps1 [-Mac AA:BB:CC:DD:EE:FF -CapacityWh <Wh>] -Apply   do it
  pwsh -NoProfile -File install.ps1 -RemoveWake [-Apply]              only the wake task: removed
  pwsh -NoProfile -File install.ps1 -Broker [-Apply]                  only the admin broker (elevated; from a release, after its install)
  pwsh -NoProfile -File install.ps1 -Unattended -Port <n> [-Apply]    the service's own update (tools/update-run.ps1): no admin
                                                                      broker even in an elevated shell, only the shortcuts that
                                                                      exist are written, no browser is no blocker
  pwsh -NoProfile -File install.ps1 -Repair -Port <n> [-Apply]        an update that was cut: nothing new is swapped in; the last
                                                                      version that passed is put back and runs, or, when this
                                                                      release is in and passed, steps 5 to 7 are done again

The admin broker of the power modes (tools/broker-task.ps1) is the elevated part: -Apply in an elevated shell installs
it after the service (step 8); -Apply in a shell that is not elevated installs the service only and names the elevated
step, install.ps1 -Broker -Apply in an elevated shell (the service never needs elevation). The broker:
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
"BluettiWatcherBroker": SYSTEM, no trigger, started on demand by the service. Its copy of the exe is stale after each
upgrade until the elevated step runs again. Once the broker is registered, the old GPU cap tasks "<prefix>GpuCap" and
"<prefix>GpuRestore" (config powerMode.taskPrefix, default BluettiWatcherEco; power-mode.ps1 gpu-task install) are
removed: the broker's GPU limit replaces them. A failed registration keeps them.

Runs from a release zip (bin\BluettiWatcher.exe beside this script: the exe is copied) or from a source checkout
(src\ beside this script: the exe is published, which needs the .NET SDK and, for NativeAOT, the MSVC linker).
Data directory: %LOCALAPPDATA%\bluetti-watcher.

Both modes first print what an interrupted run left and the state of the task (missing, disabled, ready, running);
-Apply puts it right before anything else: a task the installer left disabled (marker installer-disabled-task)
enabled and started, a bin that never passed the health check replaced by bin.old. From before that to its end -Apply holds
<data dir>\install.lock open: a second run says so and exits 2.

-Apply:
  1. config.json: written from a template only when there is none (with -Mac as the station's address and -CapacityWh
     as its battery capacity in Wh, both optional: without -Mac the page's setup card finds the station, without
     -CapacityWh known models use their built-in capacity); an existing one is never changed. A config without a mac installs too.
  2. the exe into the staging directory <data dir>\bin.new, never into the live bin: copied from the release, or
     published (tools/publish.ps1; -Fallback = trimmed self-contained single file instead of NativeAOT), then its
     service twin BluettiWatcherService.exe written beside it (the same exe with the Windows GUI subsystem: the task
     starts it, so no console window opens; BluettiWatcher.exe is a console program for the commands typed in a
     terminal). The live bin gets its twin too when it has none, so a swap undone still has what the task starts. The
     service keeps running; a failure here changes nothing
  3. shortcuts "Bluetti Watcher" on the Desktop and in the Start menu: Chrome (else Edge) --app=http://127.0.0.1:<port>/;
     the Start-menu one carries the app id BluettiWatcher (tools/shortcut.ps1), under which the service's notifications
     are Windows toasts kept in the notification centre (without it: tray balloons, which Windows keeps nowhere). Before
     the swap, so the new service's first notices are toasts already; a failure is named, not fatal
  4. the swap (tools/swap.ps1), the only downtime, seconds: the task disabled and stopped, a bounded wait until no
     process runs from bin and its files are unlocked, bin -> bin.old, bin.new -> bin; then the logon task
     "BluettiWatcher": as the current user, Interactive (the user's session, never session 0: the power-mode mutex is
     Local\), Limited, hidden, no time limit, restarted every minute on failure, one instance (IgnoreNew); a second
     trigger every 5 minutes brings it back after any exit; started at once, then /api/health must answer and
     bin.old is removed. A failed swap or no health answer: bin.old is bin again, the task enabled and started, exit 1.
  5. only then (the new exe answered): power-mode\*.ps1 copied to <data dir>\power-mode\ (each file replaced whole;
     they forward to BluettiWatcher.exe power-mode, which an older exe has not got)
  6. the 1.0.0 Python venv <data dir>\.venv, if there is one, deleted (the built-in reader does not use it); a junction
     or symlink there is unlinked, its target never followed; a failure is named, not fatal
  7. the wake task (config wakeTaskName, default "BluettiWatcherWake"; tools/wake-task.ps1): disabled, WakeToRun, one
     time trigger, a no-op action (System32 conhost.exe --headless cmd.exe /d /c exit 0) as the current user,
     interactive token, least privilege; security: Administrators, SYSTEM and the user full control (the unelevated
     service sets its time and enables it before a hibernation in a cut, wakeEveryMinutes > 0, and disables it on
     mains). Registered from XML through COM and read back; one that differs is deleted again. The same rights on the
     logon task, which the service disables and registers for its own update (also after a failed run)
  8. elevated only: the admin broker (above), then the old GPU cap tasks removed; not elevated: one line naming the
     elevated step (a broker already registered: its copy of the exe is stale until that step runs; the service tells
     a broker still older than itself 10 minutes after its start, once per version)

Exit: 0 done (or the dry run found nothing in the way; a shell that is not elevated only skips step 8) · 1 a step
failed, or the dry run found something in the way · 2 could not run (-Broker -Apply: also when not elevated; -Apply: another
install run is at work). -Unattended also: 3 the new version did not answer the health check, 4 another step failed after
the swap; the old version was put back where that was possible (the output says so).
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
    [int] $Port = 18940
)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -lt 7) { Write-Output 'install: COULD NOT RUN: needs PowerShell 7 (pwsh)'; exit 2 }
if ($Repair) { $Unattended = $true }
$repo = $PSScriptRoot
. (Join-Path $repo 'tools\swap.ps1')
. (Join-Path $repo 'tools\wake-task.ps1')
. (Join-Path $repo 'tools\broker-task.ps1')
. (Join-Path $repo 'tools\shortcut.ps1')
$root = Join-Path $env:LOCALAPPDATA 'bluetti-watcher'
$bin = Join-Path $root 'bin'
$exe = Join-Path $bin 'BluettiWatcher.exe'
# What the logon task starts: the windowless twin of the console exe (tools/swap.ps1 New-WatcherServiceExe).
$serviceExe = Join-Path $bin $script:WatcherServiceExe
# Same volume as bin: the swap is two renames.
$staging = Join-Path $root 'bin.new'
$previous = Join-Path $root 'bin.old'
# There while the installer holds the task disabled: a run after a hard kill enables the task again.
$marker = Join-Path $root 'installer-disabled-task'
$lockFile = Join-Path $root 'install.lock'
$task = $script:WatcherServiceTask
$config = Join-Path $root 'config.json'
$powerModeFrom = Join-Path $repo 'power-mode'
$powerModeTo = Join-Path $root 'power-mode'
# The 1.0.0 Python venv: the built-in reader does not use it, so the install deletes it.
$oldVenv = Join-Path $root '.venv'
# Deletes the old venv: a plain folder goes whole; a junction or symlink (at the venv, or inside it) is unlinked alone, never
# followed, so what it points at stays. A plain file is not a venv: refused. Throws on failure.
function Remove-WatcherOldVenv([string] $Path) {
    $item = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
    $isLink = { param($i) $i.LinkType -or ($i.Attributes -band [IO.FileAttributes]::ReparsePoint) }
    if (& $isLink $item) {
        if ($item.PSIsContainer) { [IO.Directory]::Delete($item.FullName) } else { [IO.File]::Delete($item.FullName) }
        return "removed the link $Path (what it points at was left as it is)"
    }
    if (-not $item.PSIsContainer) { throw "$Path is a file, not a venv" }
    foreach ($inner in @(Get-ChildItem -LiteralPath $Path -Recurse -Force -Attributes ReparsePoint -ErrorAction Stop)) {
        if ($inner.PSIsContainer) { [IO.Directory]::Delete($inner.FullName) } else { [IO.File]::Delete($inner.FullName) }
    }
    Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop
    "removed the 1.0.0 Python venv $Path"
}
# A release zip carries the exe; a checkout carries the source.
$releaseBin = Join-Path $repo 'bin'
$fromRelease = (Test-Path -LiteralPath (Join-Path $releaseBin 'BluettiWatcher.exe')) -and -not (Test-Path -LiteralPath (Join-Path $repo 'src'))
$url = "http://127.0.0.1:$Port/"
$browser = @("$env:ProgramFiles\Google\Chrome\Application\chrome.exe", "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe",
    "$env:LOCALAPPDATA\Google\Chrome\Application\chrome.exe", "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe") |
    Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
$places = @([Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('Programs'))
$shortcuts = @($places | ForEach-Object { Join-Path $_ 'Bluetti Watcher.lnk' })
# The notifications' app id: Windows reads it from a Start-menu shortcut only.
$startShortcut = $shortcuts[1]
if ($Unattended) { $shortcuts = @($shortcuts | Where-Object { $browser -and (Test-Path -LiteralPath $_) }) }
$switch = Join-Path $root 'no-hibernate'
$macPattern = '^[0-9A-Fa-f]{2}(:[0-9A-Fa-f]{2}){5}$'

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

# The fresh config.json: the station's address and battery capacity when given; every other key keeps its default
# (docs/configuration.md). Without -Mac the page's setup card finds the station; without -CapacityWh known models use
# their built-in capacity (or set it on the page).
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

# ---- the config: the existing one as it is, else the template
$problems = @()
$configNote = ''
$station = ''
$wakeName = $null
$wakeProblem = $null
if (Test-Path -LiteralPath $config) {
    try {
        $cfg = Get-Content -Raw -LiteralPath $config | ConvertFrom-Json
        # The service reads the keys case-sensitively: "MAC" is no "mac", and a wakeTaskName it does not read must not
        # name the task the installer registers.
        $keys = @($cfg.PSObject.Properties.Name)
        $wrongCase = { param($key) @($keys | Where-Object { $_ -ieq $key -and $_ -cne $key }) }
        $station = if ($keys -ccontains 'mac') { "$($cfg.mac)".Trim() } else { '' }
        if ($keys -ccontains 'wakeTaskName') { if ($cfg.wakeTaskName) { $wakeName = "$($cfg.wakeTaskName)" } }
        elseif (@(& $wrongCase 'wakeTaskName').Count) { $wakeProblem = "the key $(@(& $wrongCase 'wakeTaskName')[0]) in $config must be written exactly `"wakeTaskName`" (the service reads keys case-sensitively and would ignore it)" }
        if (-not $station -and @(& $wrongCase 'mac').Count) { $problems += "no station MAC: the key $(@(& $wrongCase 'mac')[0]) in $config must be written exactly `"mac`" (the service reads keys case-sensitively and would ignore it)" }
        elseif ($station -and $station -notmatch $macPattern) { $problems += "the mac in $config is not a Bluetooth address: $station" }
        $newOnly = @($(if ($Mac) { '-Mac' }), $(if ($PSBoundParameters.ContainsKey('CapacityWh')) { '-CapacityWh' }) | Where-Object { $_ })
        $configNote = "keep $config as it is$(if ($newOnly) { " ($($newOnly -join ' and ') $(if ($newOnly.Count -gt 1) { 'are' } else { 'is' }) used only for a new config.json)" })"
        if ($keys -cnotcontains 'capacityWh') { $configNote += "; it has no capacityWh, so known models use their built-in capacity (or set it on the page)" }
        if (-not $station) { $configNote += "; it has no mac: the page's setup card finds the station (or the cloud reads it)" }
    }
    catch { $problems += "$config cannot be read as JSON: $($_.Exception.Message)" }
}
else {
    $station = $Mac.Trim()
    if ($station -and $station -notmatch $macPattern) { $problems += "-Mac is not a Bluetooth address: $station" }
    if ($PSBoundParameters.ContainsKey('CapacityWh') -and $CapacityWh -le 0) { $problems += "-CapacityWh must be a positive number of Wh: $CapacityWh" }
    $configNote = "write $config from the template$(if ($station) { " with mac $station" } else { ' without a mac (the page''s setup card finds the station)' })$(if ($CapacityWh -gt 0) { " and capacityWh $CapacityWh" } else { ', capacityWh from the station model (or set it on the page)' })"
}
if ($wakeName) {
    $nameVerdict = Test-WatcherWakeTaskName $wakeName $task
    if ($nameVerdict -ceq 'ok') { $script:WatcherWakeTask = $wakeName } else { $wakeProblem = "wakeTaskName in ${config}: $nameVerdict" }
}
if ($wakeProblem) { $problems += $wakeProblem }

# ---- the wake task alone: removed (the way back from step 7)
if ($RemoveWake) {
    if ($wakeProblem) { Write-Output "blocked: $wakeProblem"; exit 1 }
    Step "remove the wake task '$script:WatcherWakeTask' (Bluetti Watcher then wakes nothing; set wakeEveryMinutes to 0 too)"
    if (-not $Apply) { Write-Output 'dry run: nothing changed.'; exit 0 }
    $gone = Remove-WatcherWakeTask
    Write-Output "install: $($gone.text)"
    exit $(if ($gone.ok) { 0 } else { 1 })
}

$ops = Get-WatcherSwapOps
$log = { param($text) Write-Host "install: $text" }

# A failure from here on: what runs stays as it is.
function Stop-Install([string] $why) {
    Write-Output "install: $why"
    if (& $ops.TaskExists $task) { Write-Output "install: $((Grant-WatcherTaskRights -TaskName $task -Ops $ops).text)" }
    if ($Unattended -and $script:undone) { exit $script:undone }
    exit 1
}
# The exit code of a failure after the swap (-Unattended); 0 = none.
$script:undone = 0

# ---- one install run at a time
$lock = $null
if ($Apply) {
    try {
        $null = New-Item -ItemType Directory -Force -Path $root
        $lock = Open-WatcherInstallLock $lockFile
    }
    catch { Write-Output "install: COULD NOT RUN: $lockFile cannot be opened: $($_.Exception.Message)"; exit 2 }
    if (-not $lock) { Write-Output "install: COULD NOT RUN: another install run is at work (it holds $lockFile); nothing was changed"; exit 2 }
}
try {
    # ---- what an interrupted run left goes first (no later failure may leave the task disabled or pointing at nothing),
    # then the state of the task (both modes)
    if ($Apply) {
        try { $null = Repair-WatcherInstall -Bin $bin -Previous $previous -TaskName $task -Marker $marker -Ops $ops -Log $log }
        catch { Write-Output "install: what an interrupted run left could not be repaired: $($_.Exception.Message)"; exit 1 }
    }
    else { Get-WatcherPending -Bin $bin -Previous $previous -Marker $marker -TaskName $task | ForEach-Object { Write-Output "pending: $_" } }
    Write-Output "task '$task': $(Get-WatcherTaskState -TaskName $task -Ops $ops)"

    if ($Repair) {
        Step "enable and start the task '$task'; when $bin holds this release and it passed the health check: the power-mode switch, the wake task '$script:WatcherWakeTask' and the rights again. Nothing is swapped in"
        if (-not $Apply) { Write-Output 'dry run: nothing changed.'; exit 0 }
    }
    else {
        # ---- preconditions (both modes)
        if (-not $fromRelease) {
            if (-not (Test-Path -LiteralPath (Join-Path $repo 'src\BluettiWatcher\BluettiWatcher.csproj'))) { $problems += "neither $releaseBin\BluettiWatcher.exe (a release) nor src\ (a checkout) beside install.ps1" }
            elseif (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { $problems += 'no dotnet on PATH (a source install publishes the exe; a release zip needs none)' }
        }
        if (-not (Test-Path -LiteralPath (Join-Path $powerModeFrom 'power-mode.ps1'))) { $problems += "no $powerModeFrom\power-mode.ps1 (the power-mode switch)" }
        if (-not $browser -and -not $Unattended) { $problems += 'neither Chrome nor Edge found (the shortcut needs one)' }
        $holder = & $ops.PortOwner $Port
        if ($holder) {
            $owner = (Get-Process -Id $holder -ErrorAction SilentlyContinue).Path
            if ($owner -notin @($exe, $serviceExe)) { $problems += "127.0.0.1:$Port is taken by $owner (pass -Port)" }
        }
        if ($problems) { $problems | ForEach-Object { Write-Output "blocked: $_" }; if ($Apply) { exit 2 } }

        Step "config: $configNote"

        if ($fromRelease) { Step "copy the release's $releaseBin to the staging directory $staging (one left by a failed run is removed first)" }
        else { Step "publish $(if ($Fallback) { 'trimmed self-contained single file' } else { 'NativeAOT' }) to the staging directory $staging (one left by a failed run is removed first); Bluetti Watcher keeps running through the build, a failed publish changes nothing" }
        Step "write the service twin $script:WatcherServiceExe (the exe with the Windows GUI subsystem, what the task starts: no console window) in $staging, and in $bin when it has none"
        if ($Unattended -and -not $shortcuts) { Step 'leave the shortcuts as they are (none there, or no browser for them)' }
        else { Step "create the shortcuts $($shortcuts -join ' and ') -> $browser --app=$url; $startShortcut with the app id $script:WatcherAppId (the notifications are Windows toasts under it; before the swap, so the new service's first notices are toasts)" }
        Step "swap, the only downtime (seconds): disable and stop the task '$task', wait up to 30 s until no process runs from $bin and its files are unlocked, move $bin to $previous and $staging to $bin"
        Step "register the logon task '$task': $serviceExe --port $Port as $env:USERDOMAIN\$env:USERNAME, Interactive, Limited, hidden, restart on failure, also every 5 minutes (one instance); start it and wait for ${url}api/health"
        Step "after the health check passed: remove $previous. A failed swap or no health answer: $previous is $bin again, the task '$task' enabled and started, exit 1"
        Step "copy the power-mode switch $powerModeFrom\*.ps1 to $powerModeTo (after the health check: the scripts forward to BluettiWatcher.exe power-mode)"
        if (Test-Path -LiteralPath $oldVenv) { Step "remove the 1.0.0 Python venv $oldVenv (after the health check; the built-in reader does not use it)" }
        Step "register the wake task '$script:WatcherWakeTask': disabled, WakeToRun, a time trigger the service sets, action $([Environment]::GetFolderPath('System'))\conhost.exe --headless cmd.exe /d /c exit 0 (a no-op) as $env:USERDOMAIN\$env:USERNAME, interactive token, least privilege; security: Administrators, SYSTEM, the user; read back after registering"
        Step "give the user full control of the task '$task' (the service disables and registers it for its own update)"
        if (-not $Apply) {
            if (-not $Unattended) {
                Write-Output 'elevated part (the admin broker, power modes): runs after the service when this shell is elevated, else afterwards: install.ps1 -Broker -Apply in an elevated shell'
                Write-BrokerSteps 'elevated: '
            }
            Write-Output 'dry run: nothing changed. Run with -Apply to install.'
            exit $(if ($problems) { 1 } else { 0 })
        }
    }

    try {
        # The logon trigger plus one every 5 minutes, one instance (tools/swap.ps1)
        $def = New-WatcherTaskDefinition -Exe $serviceExe -Port $Port -WorkingDirectory $root -User "$env:USERDOMAIN\$env:USERNAME"
        $register = {
            # Registered = the new version is in bin: from here to a passed health check a failure means it did not stay.
            $script:undone = 4
            & $ops.RegisterTask -Name $task -Action $def.Action -Trigger $def.Trigger -Principal $def.Principal -Settings $def.Settings `
                -Description 'Bluetti Watcher: reads the BLUETTI power station once a minute, read only; dashboard on 127.0.0.1' | Out-Null
        }
        if ($Repair) {
            if (-not (Test-Path -LiteralPath $exe)) { throw "there is no $exe to start" }
            switch (Get-WatcherTaskState -TaskName $task -Ops $ops) {
                'missing' { & $register }
                'disabled' { $null = & $ops.EnableTask $task }
            }
            # One instance (IgnoreNew): a running task stays as it is.
            $null = & $ops.StartTask $task
            Write-Output "install: the task '$task' is enabled and started"
            if (-not (Test-WatcherInstalled -Bin $bin -ReleaseBin $releaseBin)) {
                $rights = Grant-WatcherTaskRights -TaskName $task -Ops $ops
                Write-Output "install: $($rights.text)"
                exit $(if ($rights.ok) { 0 } else { 1 })
            }
            # The steps below read the config (the wake task's name).
            if ($problems) { throw ($problems -join '; ') }
        }
        else {
            # ---- 1. config, only when there is none
            $null = New-Item -ItemType Directory -Force -Path $root
            if (-not (Test-Path -LiteralPath $config)) {
                [IO.File]::WriteAllText($config, (New-WatcherConfigText $station $CapacityWh) + "`n", [Text.UTF8Encoding]::new($false))
                Write-Output "install: wrote $config"
            }

            # ---- 2. exe, into the staging directory: the service keeps running
            Clear-WatcherStaging -Staging $staging -Log $log
            # The live bin first: a swap that is undone puts it back under a task that starts the twin.
            if ((Test-Path -LiteralPath $exe) -and (New-WatcherServiceExe -Dir $bin)) { Write-Output "install: wrote $serviceExe" }
            if ($fromRelease) {
                Copy-Item -LiteralPath $releaseBin -Destination $staging -Recurse
            }
            else {
                $args2 = @('-NoProfile', '-File', (Join-Path $repo 'tools\publish.ps1'), '-Out', $staging)
                if ($Fallback) { $args2 += '-Fallback' }
                & pwsh @args2
                $code = $LASTEXITCODE
                if ($code -ne 0) { throw "the publish failed (exit $code); $bin was not touched; the task '$task' is $(Get-WatcherTaskState -TaskName $task -Ops $ops)" }
            }
            $null = New-WatcherServiceExe -Dir $staging
            # The SHA-256 the broker's copy must have (step 8), taken by this run: the release's exe, or the one it just published.
            $brokerSha = Get-WatcherExeSha256 $(if ($fromRelease) { Join-Path $releaseBin 'BluettiWatcher.exe' } else { Join-Path $staging 'BluettiWatcher.exe' })

            # ---- 3. shortcuts, before the swap: the new service's first notices are toasts only when the Start-menu shortcut
            # already carries the app id. A failure is named, not fatal: the service runs, its notifications are then tray balloons.
            foreach ($lnk in $shortcuts) {
                try { Set-WatcherShortcut -Path $lnk -Browser $browser -Url $url -AppId $(if ($lnk -eq $startShortcut) { $script:WatcherAppId } else { '' }) }
                catch { Write-Output "install: the shortcut $lnk could not be written ($($_.Exception.Message)); the notifications stay tray balloons until a run that writes it" }
            }

            # ---- 4. swap, logon task, health
            # Any answer but 200 is "not yet": a refused connection, a timeout, an error status.
            $health = {
                $ok = Wait-WatcherHealth -TimeoutSec 30 -Probe {
                    try { (Invoke-WebRequest -Uri "${url}api/health" -UseBasicParsing -TimeoutSec 3).StatusCode -eq 200 } catch { $false }
                }
                if (-not $ok) { $script:undone = 3; Write-Host "install: ${url}api/health did not answer 200 within 30 s (see $root\service.log)" }
                $ok
            }
            Install-WatcherBinaries -Bin $bin -Staging $staging -Previous $previous -TaskName $task -Marker $marker -Ops $ops -Register $register -Health $health -Log $log
            $script:undone = 0
            Write-Output "install: ${url}api/health answers"
        }

        # ---- 5. the power-mode scripts, once the new exe answers: they forward to BluettiWatcher.exe power-mode, which an
        # older exe has not got (a failed swap keeps the older scripts with the older exe); each file replaced whole
        $null = New-Item -ItemType Directory -Force -Path $powerModeTo
        foreach ($f in @(Get-ChildItem -LiteralPath $powerModeFrom -Filter '*.ps1' -File)) {
            $to = Join-Path $powerModeTo $f.Name
            Copy-Item -LiteralPath $f.FullName -Destination "$to.new" -Force
            Sync-WatcherPath "$to.new" $log
            Move-Item -LiteralPath "$to.new" -Destination $to -Force
        }
        Write-Output "install: power-mode scripts in $powerModeTo"

        # ---- 6. the 1.0.0 Python venv: the built-in reader does not use it; a failure is named, not fatal
        if (Test-Path -LiteralPath $oldVenv) {
            try {
                Write-Output "install: $(Remove-WatcherOldVenv $oldVenv)"
            }
            catch { Write-Output "install: could not remove the 1.0.0 Python venv $oldVenv ($($_.Exception.Message)); delete it by hand" }
        }
    }
    catch { Stop-Install $_.Exception.Message }
    Write-Output "install: no-hibernate $(if (Test-Path -LiteralPath $switch) { "present ($switch): hibernation off" } else { 'absent: hibernation on' })"

    # ---- 7. the wake task: a failure leaves the service running without a wake (exit 1 at the end)
    $wakeTask = Register-WatcherWakeTask
    Write-Output "install: $($wakeTask.text)"

    $rights = Grant-WatcherTaskRights -TaskName $task -Ops $ops
    Write-Output "install: $($rights.text)"
    $ok = $wakeTask.ok -and $rights.ok

    # ---- 8. the admin broker, elevated only; then the old GPU cap tasks
    if (-not $Unattended) {
        $sid = if ($elevated) { Get-WatcherServiceUserSid -TaskName $task } else { $null }
        $brokerStep = Invoke-WatcherBrokerStep -Elevated $elevated -Root $brokerRoot -Exchange $brokerExchange -OldRoot $oldBrokerRoot -SourceExe $exe -Sid $sid -Prefix $gpuTaskPrefix -Sha256 $brokerSha
        Write-Output "install: $($brokerStep.text)"
        $ok = $ok -and $brokerStep.ok
    }
    Write-Output "install: done - $url"
    exit $(if ($ok) { 0 } else { 1 })
}
finally { if ($lock) { $lock.Dispose() } }
