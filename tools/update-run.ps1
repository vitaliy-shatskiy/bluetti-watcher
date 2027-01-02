<#
update-run.ps1 - installs the release it lies in, from the temporary task BluettiWatcherUpdate, and repairs an update that
a power loss cut. It runs from <data dir>\update\<version>\pkg\tools and finds every path from its own.

  pwsh -NoProfile -File update-run.ps1 -Register   the service, once <data dir>\update\request.json is written: registers
                                                   the temporary task (the user, at logon and every 5 minutes) and starts it
  pwsh -NoProfile -File update-run.ps1             the task's action

One run of the task:
  1. request.json for this version { "version", "from", "port", "auto", "requestedAt" } is renamed to running.json, so it is
     used once, and install.ps1 -Unattended -Apply installs. Without one, install.ps1 -Repair -Apply swaps nothing in: it puts
     the last version that passed back, or finishes the steps after the health check.
     A request older than 10 minutes, or than the start of Windows, is removed and nothing is installed: an update needs the
     mains, and after a power loss this script cannot ask the station for it.
  2. install.ps1 is a child process: after 4 minutes it is ended with every process it started, and the next run repairs.
  3. Once the task BluettiWatcher is enabled and bin holds an exe that passed the health check: result.json, then the
     temporary task goes. Until then it stays and runs again.

result.json: { "outcome", "from", "to", "reason", "warning" }
  outcome  updated · rolled-back (swapped in, then the old version put back) · unchanged (never swapped in) · repaired (a cut
           or ended run put right, the old version runs)
  reason   null when updated, else health · installer-failed · hung · interrupted
  warning  step-failed when updated and a step after the health check failed, else null
The installer's output goes to <data dir>\update.log.

Exit: 0 the update is over (-Register: the task is registered and started) · 1 the next run goes on (-Register: refused) ·
2 could not run.
#>
[CmdletBinding()]
param(
    [switch] $Register,
    # The tests shorten it.
    [ValidateRange(1, 240)][int] $LimitSec = 240
)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -lt 7) { Write-Output 'update-run: COULD NOT RUN: needs PowerShell 7 (pwsh)'; exit 2 }
$pkg = Split-Path -Parent $PSScriptRoot
$update = Split-Path -Parent (Split-Path -Parent $pkg)
$version = Split-Path -Leaf (Split-Path -Parent $pkg)
$versionPattern = '^\d+\.\d+\.\d+\z'
$root = Join-Path $env:LOCALAPPDATA 'bluetti-watcher'
# install.ps1 works on that data directory: from any other place this would install into one and report in another.
if ((Split-Path -Leaf $pkg) -ne 'pkg' -or $version -cnotmatch $versionPattern -or $update -ne (Join-Path $root 'update')) {
    Write-Output "update-run: COULD NOT RUN: $pkg is not $root\update\<version>\pkg"
    exit 2
}
. (Join-Path $PSScriptRoot 'swap.ps1')
$ops = Get-WatcherSwapOps
$bin = Join-Path $root 'bin'
$task = $script:WatcherServiceTask
$requestFile = Join-Path $update 'request.json'
$runningFile = Join-Path $update 'running.json'
$resultFile = Join-Path $update 'result.json'
$logFile = Join-Path $root 'update.log'
$maxLogBytes = 1MB

# A log that cannot be written never stops a repair.
function Write-UpdateLog([string] $Text) {
    Write-Output "update-run: $Text"
    try { [IO.File]::AppendAllText($logFile, "$([DateTimeOffset]::Now.ToString('yyyy-MM-dd HH:mm:ss zzz', [cultureinfo]::InvariantCulture)) $Text`n") }
    catch { Write-Output "update-run: $logFile was not written: $($_.Exception.Message)" }
}

# Whole or not at all, and on the disk before the step that relies on it.
function Save-UpdateFile([string] $Path, [hashtable] $Value) {
    [IO.File]::WriteAllText("$Path.tmp", ($Value | ConvertTo-Json -Compress))
    Sync-WatcherPath "$Path.tmp"
    [IO.File]::Move("$Path.tmp", $Path, $true)
}

# request.json or running.json -> a hashtable with a checked version, from, port and requestedAt (UTC); $null when there is
# none or it is not one.
function Read-UpdateFile([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    try { $r = Get-Content -Raw -LiteralPath $Path | ConvertFrom-Json -AsHashtable } catch { return $null }
    if ($r -isnot [hashtable] -or "$($r.version)" -cnotmatch $versionPattern -or $r.port -isnot [long] -or $r.port -lt 1 -or $r.port -gt 65535 -or $r.requestedAt -isnot [datetime]) { return $null }
    if ($null -ne $r.from -and "$($r.from)" -cnotmatch $versionPattern) { return $null }
    $r.requestedAt = $r.requestedAt.ToUniversalTime()
    $r
}

# install.ps1 in a child process, its output in the log -> its exit code; $null when it was ended at the limit.
function Invoke-UpdateInstaller([string[]] $Arguments) {
    $start = [Diagnostics.ProcessStartInfo]::new([Environment]::ProcessPath)
    foreach ($a in @('-NoProfile', '-NonInteractive', '-File', (Join-Path $pkg 'install.ps1')) + $Arguments) { $start.ArgumentList.Add($a) }
    $start.WorkingDirectory = $root
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $child = [Diagnostics.Process]::Start($start)
    $readers = [Collections.Generic.List[IO.StreamReader]]@($child.StandardOutput, $child.StandardError)
    $lines = [Collections.Generic.List[Threading.Tasks.Task]]@($readers | ForEach-Object { $_.ReadLineAsync() })
    $written = 0
    while ($readers.Count -and $clock.Elapsed.TotalSeconds -lt $LimitSec) {
        $i = [Threading.Tasks.Task]::WaitAny($lines.ToArray(), 500)
        # Silent and gone: a process it started still holds the pipe, nothing more is to come from the installer.
        if ($i -lt 0) { if ($child.HasExited) { break }; continue }
        $line = $lines[$i].Result
        if ($null -eq $line) { $readers.RemoveAt($i); $lines.RemoveAt($i); continue }
        if ($written -lt $maxLogBytes) { $null = Write-UpdateLog $line; $written += $line.Length + 30 }
        $lines[$i] = $readers[$i].ReadLineAsync()
    }
    $left = [int][Math]::Max(0, $LimitSec * 1000 - $clock.ElapsedMilliseconds)
    if ($child.WaitForExit($left)) { return $child.ExitCode }
    $child.Kill($true)
    $null = $child.WaitForExit(10000)
    $null
}

try {
    if ($Register) {
        $request = Read-UpdateFile $requestFile
        if (-not $request -or $request.version -cne $version) { Write-Output "update-run: REFUSED: $requestFile is no request for $version"; exit 1 }
        # A power loss right after this must not leave the task with empty scripts.
        Sync-WatcherPath $pkg
        Sync-WatcherPath $requestFile
        $def = New-WatcherUpdateTaskDefinition -Script $PSCommandPath -WorkingDirectory $root -User "$env:USERDOMAIN\$env:USERNAME"
        try {
            $null = & $ops.RegisterTask -Name $script:WatcherUpdateTask @def -Description 'Bluetti Watcher: installs an update, or repairs one that a power loss cut; removes itself'
            $null = & $ops.StartTask $script:WatcherUpdateTask
        }
        catch {
            Write-Output "update-run: REFUSED: the task '$script:WatcherUpdateTask' was not registered and started: $($_.Exception.Message)"
            # Registered but not started: its trigger would install what the service reports as refused.
            if (& $ops.TaskExists $script:WatcherUpdateTask) { $null = & $ops.RemoveTask $script:WatcherUpdateTask }
            exit 1
        }
        Write-Output "update-run: the task '$script:WatcherUpdateTask' is registered and started"
        exit 0
    }

    if ((Test-Path -LiteralPath $logFile) -and (Get-Item -LiteralPath $logFile).Length -gt $maxLogBytes) { try { Remove-Item -LiteralPath $logFile -Force } catch { Write-UpdateLog "the old log stays: $($_.Exception.Message)" } }

    # ---- 1. the request, used once
    $installing = $false
    $request = Read-UpdateFile $requestFile
    if ($request -and $request.version -ceq $version) {
        $age = [DateTime]::UtcNow - $request.requestedAt
        # One minute ahead: the clock was set back a little since. Further ahead says nothing about its age.
        if ($age.TotalMinutes -gt 10 -or $age.TotalMinutes -lt -1 -or $age -gt (& $ops.Uptime)) {
            Write-UpdateLog "the request of $($request.requestedAt.ToString('u')) to install $version is stale or older than the start of Windows: not installed"
            $request.unstarted = $true
            $request.reason = 'interrupted'
            Save-UpdateFile $runningFile $request
            Remove-Item -LiteralPath $requestFile -Force
        }
        else {
            [IO.File]::Move($requestFile, $runningFile, $true)
            $installing = $true
            Write-UpdateLog "installing $version over $($request.from)"
        }
    }
    elseif (-not $request -and (Test-Path -LiteralPath $requestFile)) {
        Write-UpdateLog "$requestFile is not a request: removed"
        Remove-Item -LiteralPath $requestFile -Force
    }

    # ---- 2. the installer
    $run = Read-UpdateFile $runningFile
    $arguments = @($(if ($installing) { '-Unattended' } else { '-Repair' }), '-Apply') + $(if ($run) { '-Port', "$($run.port)" })
    $code = Invoke-UpdateInstaller $arguments
    if ($null -eq $code) {
        Write-UpdateLog "the installer did not end within $LimitSec s and was ended; the next run repairs"
        if ($run -and -not $run.outcome -and -not $run.unstarted) { $run.reason = 'hung'; Save-UpdateFile $runningFile $run }
        exit 1
    }
    Write-UpdateLog "the installer ended with exit code $code"

    # ---- 3. what is on the disk decides, not the exit code: 1 also stands for a step that failed after the health check
    $updated = Test-WatcherInstalled -Bin $bin -ReleaseBin (Join-Path $pkg 'bin')
    if ($run -and -not $run.outcome) {
        if ($updated) { $run.outcome = 'updated'; $run.reason = $null; $run.warning = if ($code -ne 0) { 'step-failed' } }
        elseif (-not $installing) { $run.outcome = if ($run.unstarted) { 'unchanged' } else { 'repaired' }; $run.reason ??= 'interrupted' }
        else {
            # 3 and 4: install.ps1 -Unattended, the new version was swapped in and did not stay
            $run.outcome = if ($code -in 3, 4) { 'rolled-back' } else { 'unchanged' }
            $run.reason = if ($code -eq 3) { 'health' } else { 'installer-failed' }
        }
    }
    $passed = (Test-Path -LiteralPath (Join-Path $bin $script:WatcherExe)) -and -not (Test-WatcherUnverified $bin)
    # A repair that did not run (2: another install run holds the lock) proves nothing about the state it saw.
    if (-not $passed -or -not (& $ops.TaskEnabled $task) -or (-not $installing -and $code -eq 2)) {
        Write-UpdateLog 'no version that passed the health check runs yet, or another install run is at work; the next run goes on'
        # The reason is kept for the run that ends it; the outcome is that run's.
        if ($run) { $run.Remove('outcome'); $run.Remove('warning'); Save-UpdateFile $runningFile $run }
        exit 1
    }
    if ($run) {
        # The verdict is saved before it is handed over: a cut from here on repeats this result, never another.
        Save-UpdateFile $runningFile $run
        Save-UpdateFile $resultFile @{ outcome = $run.outcome; from = $run.from; to = $run.version; reason = $run.reason; warning = $run.warning }
        Remove-Item -LiteralPath $runningFile -Force
        Write-UpdateLog "$($run.outcome) $($run.from) -> $($run.version) $($run.reason) $($run.warning)"
    }
    if (& $ops.TaskExists $script:WatcherUpdateTask) { $null = & $ops.RemoveTask $script:WatcherUpdateTask }
    exit 0
}
catch {
    Write-UpdateLog "COULD NOT RUN: $($_.Exception.Message) at line $($_.InvocationInfo.ScriptLineNumber)"
    exit 2
}
