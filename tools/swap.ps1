<#
swap.ps1 - the new binaries go live: published into a staging directory while the service runs, swapped in only after
the publish succeeded. Functions only: install.ps1 dot-sources it and passes the real paths; tools/test-swap.ps1
passes temp directories and fake task operations. Dot-sourcing changes nothing.

Rules:
  - the live bin is never a build output: the service runs through the whole publish
  - the task is disabled before it is stopped (restart-on-failure and the 5-minute trigger would start the old exe
    again mid-swap), and the swap waits, bounded, until no process runs from bin and none of its files is held
  - the swap is two directory renames on one volume: bin -> bin.old, bin.new -> bin
  - a bin that has not passed the health check carries the file .unverified; bin.old is the last version that passed
    and is never deleted while bin carries it: the next run puts bin.old back first
  - bin.old is kept until the health check passed; any failure after the first rename puts it back and starts it
  - a task this code disabled is enabled again on every way out; while it is disabled the marker file
    installer-disabled-task lies next to bin, so a run after a hard kill or a power loss enables and starts it first.
    A task disabled by anything else (the user) has no marker and is left as it is
  - the staged files are on the disk before the first rename: a power loss leaves whole files or the old bin
  - one install run at a time: it holds an unshared handle on install.lock, which Windows closes with the process
#>
. (Join-Path $PSScriptRoot 'wake-task.ps1')

$script:WatcherExe = 'BluettiWatcher.exe'
# What the logon task starts: BluettiWatcher.exe is a console program (a terminal waits for it), and a task that starts a
# console program opens a console window; the twin is the same exe with the Windows (GUI) subsystem and opens none.
$script:WatcherServiceExe = 'BluettiWatcherService.exe'
$script:WatcherUnverified = '.unverified'
# The temporary task that runs tools/update-run.ps1 while an update is under way.
$script:WatcherUpdateTask = 'BluettiWatcherUpdate'

function Write-WatcherLog {
    param($Log, [string] $Text)
    # A logger that fails never fails a step: a swap that worked is not undone for its log line.
    if ($Log) { try { $null = & $Log $Text } catch { Write-Warning "install log failed: $($_.Exception.Message)" } }
}

# The processes that run from the directory. One query: without elevation Get-Process throws and catches inside for the
# path of every process of another account, seconds of downtime on each look.
function Get-WatcherProcessIn {
    param([Parameter(Mandatory)][string] $Dir)
    $prefix = $Dir.TrimEnd('\') + '\'
    Get-CimInstance -ClassName Win32_Process -Property ProcessId, Name, ExecutablePath |
        Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) }
}

# The task and process operations install.ps1 uses. The tests pass fakes with the same keys.
function Get-WatcherTaskOps {
    @{
        TaskExists  = { param($name) [bool](Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue) }
        TaskEnabled = { param($name) $t = Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue; [bool]$t -and "$($t.State)" -ne 'Disabled' }
        DisableTask = { param($name) $null = Disable-ScheduledTask -TaskName $name }
        EnableTask  = { param($name) $null = Enable-ScheduledTask -TaskName $name }
        StopTask    = { param($name) Stop-ScheduledTask -TaskName $name }
        ProcessesIn = {
            param($dir)
            @(Get-WatcherProcessIn $dir | ForEach-Object { "$([IO.Path]::GetFileNameWithoutExtension($_.Name)) (pid $($_.ProcessId))" })
        }
        Sleep       = { param($ms) Start-Sleep -Milliseconds $ms }
    }
}

# Until the probe answers true or the time is up. The probe is a script block returning a boolean.
function Wait-WatcherHealth {
    param([Parameter(Mandatory)][scriptblock] $Probe, [int] $TimeoutSec = 30, [int] $PollMs = 1000, [scriptblock] $Sleep = { param($ms) Start-Sleep -Milliseconds $ms })
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSec)
    while ($true) {
        if (& $Probe) { return $true }
        if ([DateTime]::UtcNow -ge $deadline) { return $false }
        $null = & $Sleep $PollMs
    }
}

# Get-WatcherTaskOps plus what only the swap needs. The tests pass fakes with the same keys.
function Get-WatcherSwapOps {
    $ops = Get-WatcherTaskOps
    $ops.StartTask = { param($name) Start-ScheduledTask -TaskName $name }
    $ops.TaskRunning = { param($name) $t = Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue; [bool]$t -and "$($t.State)" -eq 'Running' }
    # The installed exe only: a process started by hand outlives Stop-ScheduledTask.
    $ops.KillIn = {
        param($dir)
        # One that is gone by now is no error; one that cannot be ended is named by the wait that follows.
        Get-WatcherProcessIn $dir | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    }
    $ops.MoveDir = { param($from, $to) [IO.Directory]::Move($from, $to) }
    $ops.GetSddl = (Get-WatcherWakeTaskOps).GetSddl
    # 0x10 = TASK_DONT_ADD_PRINCIPAL_ACE: the list is written as given
    $ops.SetSddl = { param($name, $sddl) $svc = New-Object -ComObject 'Schedule.Service'; $svc.Connect(); $svc.GetFolder('\').GetTask($name).SetSecurityDescriptor($sddl, 0x10) }
    # The only registration of the logon task and of the temporary update task.
    $ops.RegisterTask = {
        param($Name, $Action, $Trigger, $Principal, $Settings, $Description)
        $null = Register-ScheduledTask -TaskName $Name -Action $Action -Trigger $Trigger -Principal $Principal -Settings $Settings -Description $Description -Force
    }
    $ops.RemoveTask = { param($name) Unregister-ScheduledTask -TaskName $name -Confirm:$false }
    # The process that listens on 127.0.0.1:<port>, $null when none does.
    $ops.PortOwner = { param($port) (Get-NetTCPConnection -LocalAddress 127.0.0.1 -LocalPort $port -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1).OwningProcess }
    # Since Windows started.
    $ops.Uptime = { [TimeSpan]::FromMilliseconds([Environment]::TickCount64) }
    $ops
}

# The handle that makes this the only install run, to be disposed at its end; $null when another run holds it. Throws
# when the file cannot be opened for another reason.
function Open-WatcherInstallLock {
    param([Parameter(Mandatory)][string] $Path)
    try { [IO.File]::Open($Path, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None) }
    catch {
        # 0x80070020 = ERROR_SHARING_VIOLATION
        if ($_.Exception.InnerException.HResult -eq -2147024864) { return $null }
        throw
    }
}

# The file, or every file under the directory, written through to the disk. One that cannot be opened is a log line.
function Sync-WatcherPath {
    param([Parameter(Mandatory)][string] $Path, $Log)
    foreach ($f in Get-ChildItem -LiteralPath $Path -Recurse -File -Force) {
        try { $h = [IO.File]::Open($f.FullName, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::ReadWrite); try { $h.Flush($true) } finally { $h.Dispose() } }
        catch { Write-WatcherLog $Log "$($f.FullName) was not flushed to the disk: $($_.Exception.Message)" }
    }
}

# The user's full control of the logon task: registered from an elevated shell it gives the user read only, and the
# service, which runs without elevation, could neither disable nor register it for an update. The same access list as the
# wake task's; the task runs with the user's own rights, so this gives the user nothing new. @{ ok; text }, never throws.
function Grant-WatcherTaskRights {
    param([Parameter(Mandatory)][string] $TaskName, [Parameter(Mandatory)][hashtable] $Ops)
    try {
        if ((Test-WatcherWakeTaskSddl (& $Ops.GetSddl $TaskName)) -cne 'ok') { $null = & $Ops.SetSddl $TaskName (Get-WatcherWakeTaskSddl) }
        $verdict = Test-WatcherWakeTaskSddl (& $Ops.GetSddl $TaskName)
        if ($verdict -cne 'ok') { return @{ ok = $false; text = "the user has no full control of the task '$TaskName' ($verdict)" } }
        @{ ok = $true; text = "the user has full control of the task '$TaskName'" }
    }
    catch { @{ ok = $false; text = "the user has no full control of the task '$TaskName' ($($_.Exception.Message)): run install.ps1 -Apply in an elevated shell once" } }
}

# True when bin holds the exe of this release and it passed the health check.
function Test-WatcherInstalled {
    param([Parameter(Mandatory)][string] $Bin, [Parameter(Mandatory)][string] $ReleaseBin)
    $installed = Join-Path $Bin $script:WatcherExe
    (Test-Path -LiteralPath $installed) -and -not (Test-WatcherUnverified $Bin) -and
    (Get-FileHash -LiteralPath $installed -Algorithm SHA256).Hash -ceq (Get-FileHash -LiteralPath (Join-Path $ReleaseBin $script:WatcherExe) -Algorithm SHA256).Hash
}

# True while the binaries of the directory have not passed the health check.
function Test-WatcherUnverified {
    param([Parameter(Mandatory)][string] $Bin)
    Test-Path -LiteralPath (Join-Path $Bin $script:WatcherUnverified)
}

# missing · disabled · ready · running.
function Get-WatcherTaskState {
    param([Parameter(Mandatory)][string] $TaskName, [Parameter(Mandatory)][hashtable] $Ops)
    if (-not (& $Ops.TaskExists $TaskName)) { 'missing' }
    elseif (-not (& $Ops.TaskEnabled $TaskName)) { 'disabled' }
    elseif (& $Ops.TaskRunning $TaskName) { 'running' }
    else { 'ready' }
}

# The marker first: a run killed right after the disable must find it.
function Disable-WatcherTask {
    param([Parameter(Mandatory)][string] $TaskName, [Parameter(Mandatory)][string] $Marker, [Parameter(Mandatory)][hashtable] $Ops)
    [IO.File]::WriteAllText($Marker, "the installer disabled the task '$TaskName' for a swap; the next install run enables and starts it")
    # On the disk first: a power loss that kept the disabled task but not its marker would leave it disabled for good.
    Sync-WatcherPath $Marker
    $null = & $Ops.DisableTask $TaskName
}

# Throws only when the enable itself failed. A marker that will not go is one log line: the task is enabled, and the
# next install run enables it once more and removes the marker.
function Enable-WatcherTask {
    param([Parameter(Mandatory)][string] $TaskName, [Parameter(Mandatory)][string] $Marker, [Parameter(Mandatory)][hashtable] $Ops, $Log)
    $null = & $Ops.EnableTask $TaskName
    try { if (Test-Path -LiteralPath $Marker) { Remove-Item -LiteralPath $Marker -Force } }
    catch { Write-WatcherLog $Log "the task '$TaskName' is enabled; its marker $Marker was not removed ($($_.Exception.Message)), the next install run removes it" }
}

# What bin.old is called: it passed the health check unless it carries the mark itself.
function Get-WatcherPreviousName {
    param([Parameter(Mandatory)][string] $Previous)
    if (Test-WatcherUnverified $Previous) { 'the previous binaries (they never passed the health check either)' } else { 'the last version that passed the health check' }
}

# What an interrupted run left, one line each; reads only. Repair-WatcherInstall puts each right.
function Get-WatcherPending {
    param([Parameter(Mandatory)][string] $Bin, [Parameter(Mandatory)][string] $Previous, [Parameter(Mandatory)][string] $Marker, [Parameter(Mandatory)][string] $TaskName)
    $hasPrevious = Test-Path -LiteralPath $Previous -PathType Container
    if (Test-Path -LiteralPath $Marker) { "an interrupted install left the task '$TaskName' DISABLED ($Marker): -Apply enables and starts it before anything else" }
    if ($hasPrevious -and -not (Test-Path -LiteralPath $Bin)) { "no $Bin, a swap was cut half way: -Apply makes $Previous $Bin again first" }
    elseif ($hasPrevious -and (Test-WatcherUnverified $Bin)) { "$Bin never passed the health check: -Apply puts $(Get-WatcherPreviousName $Previous) ($Previous) back first" }
}

# The files of a directory another process holds open.
function Get-WatcherHeldFile {
    param([Parameter(Mandatory)][string] $Dir)
    if (-not (Test-Path -LiteralPath $Dir -PathType Container)) { return @() }
    @(foreach ($f in Get-ChildItem -LiteralPath $Dir -File -Force) {
            try { $h = [IO.File]::Open($f.FullName, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None); $h.Dispose() }
            catch { $f.Name }
        })
}

# '' once no process runs from the directory and none of its files is held; otherwise, after the wait, what stays.
function Wait-WatcherBinFree {
    param([Parameter(Mandatory)][string] $Dir, [Parameter(Mandatory)][hashtable] $Ops, [int] $TimeoutSec = 30, [int] $PollMs = 500)
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSec)
    while ($true) {
        $left = @(& $Ops.ProcessesIn $Dir)
        $held = @(Get-WatcherHeldFile $Dir)
        if ($left.Count -eq 0 -and $held.Count -eq 0) { return '' }
        if ([DateTime]::UtcNow -ge $deadline) {
            return (@($(if ($left.Count) { "running: $($left -join ', ')" }), $(if ($held.Count) { "held open: $($held -join ', ')" })) | Where-Object { $_ }) -join '; '
        }
        $null = & $Ops.Sleep $PollMs
    }
}

# What an interrupted run left, put right before anything else. True when something was repaired.
#   - no bin, bin.old there (a swap cut between its two renames): bin.old is bin again
#   - bin never passed the health check and bin.old is there: bin.old is bin again
#   - the marker of a task this installer disabled: the task enabled and started
function Repair-WatcherInstall {
    param(
        [Parameter(Mandatory)][string] $Bin,
        [Parameter(Mandatory)][string] $Previous,
        [Parameter(Mandatory)][string] $TaskName,
        [Parameter(Mandatory)][string] $Marker,
        [Parameter(Mandatory)][hashtable] $Ops,
        $Log,
        [int] $TimeoutSec = 30,
        [int] $PollMs = 500
    )
    $did = $false
    $exists = [bool](& $Ops.TaskExists $TaskName)
    try {
        if (-not (Test-Path -LiteralPath $Previous -PathType Container)) { }
        elseif (-not (Test-Path -LiteralPath $Bin)) {
            $null = & $Ops.MoveDir $Previous $Bin
            Write-WatcherLog $Log "an interrupted swap is repaired: $Previous is $Bin again"
            if (Test-Path -LiteralPath "$Bin.failed") { try { Remove-Item -LiteralPath "$Bin.failed" -Recurse -Force } catch { Write-WatcherLog $Log "$Bin.failed was not removed: $($_.Exception.Message)" } }
            $did = $true
        }
        elseif (Test-WatcherUnverified $Bin) {
            if ($exists -and (& $Ops.TaskEnabled $TaskName)) { Disable-WatcherTask -TaskName $TaskName -Marker $Marker -Ops $Ops }
            if ($exists) { $null = & $Ops.StopTask $TaskName }
            $null = & $Ops.KillIn $Bin
            $busy = Wait-WatcherBinFree -Dir $Bin -Ops $Ops -TimeoutSec $TimeoutSec -PollMs $PollMs
            $what = Get-WatcherPreviousName $Previous
            if ($busy) { throw "$Bin never passed the health check and is still in use after $TimeoutSec s ($busy); $what stay(s) in $Previous" }
            $failed = "$Bin.failed"
            if (Test-Path -LiteralPath $failed) { Remove-Item -LiteralPath $failed -Recurse -Force }
            $null = & $Ops.MoveDir $Bin $failed
            try { $null = & $Ops.MoveDir $Previous $Bin }
            catch { $e = $_; $null = & $Ops.MoveDir $failed $Bin; throw $e }
            try { Remove-Item -LiteralPath $failed -Recurse -Force } catch { Write-WatcherLog $Log "$failed was not removed: $($_.Exception.Message)" }
            Write-WatcherLog $Log "$Bin had never passed the health check: $what ($Previous) is $Bin again"
            $did = $true
        }
    }
    finally {
        if (Test-Path -LiteralPath $Marker) {
            if ($exists) {
                Enable-WatcherTask -TaskName $TaskName -Marker $Marker -Ops $Ops -Log $Log
                if (Test-Path -LiteralPath (Join-Path $Bin $script:WatcherExe)) {
                    $null = & $Ops.StartTask $TaskName
                    Write-WatcherLog $Log "the task '$TaskName' is enabled and started: an install run had left it disabled"
                }
                else { Write-WatcherLog $Log "the task '$TaskName' is enabled, not started: an install run had left it disabled, and there is no exe in $Bin to start" }
            }
            else { Remove-Item -LiteralPath $Marker -Force }
            $did = $true
        }
    }
    $did
}

# The logon task's definition, nothing registered: install.ps1 registers it, the tests read it.
# Restart-on-failure covers a run that fails to start, not a process that ran and exited non-zero: the second trigger
# repeats every 5 minutes, indefinitely (no -RepetitionDuration), and with IgnoreNew a running instance is left alone,
# so a process that exited with any code is back within 5 minutes.
function New-WatcherTaskDefinition {
    param(
        [Parameter(Mandatory)][string] $Exe,
        [Parameter(Mandatory)][int] $Port,
        [Parameter(Mandatory)][string] $WorkingDirectory,
        [Parameter(Mandatory)][string] $User
    )
    @{
        Action    = New-ScheduledTaskAction -Execute $Exe -Argument "--port $Port" -WorkingDirectory $WorkingDirectory
        Trigger   = @(
            New-ScheduledTaskTrigger -AtLogOn -User $User
            New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 5)
        )
        Principal = New-ScheduledTaskPrincipal -UserId $User -LogonType Interactive -RunLevel Limited
        Settings  = New-ScheduledTaskSettingsSet -Hidden -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable `
            -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -MultipleInstances IgnoreNew
    }
}

# The PowerShell a task may keep: the Store's lies in a folder of its version, gone with its next update, and the scheduler
# would then start nothing and call it a success; its alias in the user's folder stays.
function Get-WatcherPwshPath {
    param([string] $Path = [Environment]::ProcessPath, [string] $Alias = (Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\pwsh.exe'))
    if ($Path -match '\\WindowsApps\\Microsoft\.PowerShell_' -and (Test-Path -LiteralPath $Alias)) { $Alias } else { $Path }
}

# The temporary task's definition: the logon task's user, triggers and settings. conhost --headless: no window. The time
# limit ends only conhost, never the script behind it (the script ends its own child after 4 minutes): it frees the task
# for its next run should the script itself hang.
function New-WatcherUpdateTaskDefinition {
    param(
        [Parameter(Mandatory)][string] $Script,
        [Parameter(Mandatory)][string] $WorkingDirectory,
        [Parameter(Mandatory)][string] $User
    )
    $conhost = Join-Path ([Environment]::GetFolderPath('System')) 'conhost.exe'
    $def = New-WatcherTaskDefinition -Exe $conhost -Port 0 -WorkingDirectory $WorkingDirectory -User $User
    $def.Action = New-ScheduledTaskAction -Execute $conhost -WorkingDirectory $WorkingDirectory `
        -Argument "--headless `"$(Get-WatcherPwshPath)`" -NoProfile -NonInteractive -File `"$Script`""
    $def.Settings.ExecutionTimeLimit = 'PT5M'
    # No restart on failure: the 5-minute trigger is the next run.
    $def.Settings.RestartCount = 0
    $def.Settings.RestartInterval = $null
    $def
}

# The service twin of $Dir\BluettiWatcher.exe: a copy whose PE Subsystem field is 2 (Windows GUI), written beside it.
# Made only when missing: the twin in a live bin is running and cannot be replaced, and a staging directory starts
# empty. True when it was written. Throws, writing nothing, on a file that is not a PE image.
function New-WatcherServiceExe {
    param([Parameter(Mandatory)][string] $Dir)
    $twin = Join-Path $Dir $script:WatcherServiceExe
    if (Test-Path -LiteralPath $twin) { return $false }
    $source = Join-Path $Dir $script:WatcherExe
    $bytes = [IO.File]::ReadAllBytes($source)
    $pe = if ($bytes.Length -ge 0x40 -and $bytes[0] -eq 0x4D -and $bytes[1] -eq 0x5A) { [BitConverter]::ToInt32($bytes, 0x3C) } else { -1 }
    # Subsystem: offset 68 of the optional header, which follows the 4-byte signature and the 20-byte file header.
    $at = $pe + 24 + 68
    if ($pe -lt 0x40 -or $at + 2 -gt $bytes.Length -or [BitConverter]::ToUInt32($bytes, $pe) -ne 0x4550) { throw "$source is not a Windows exe (no PE header); no $script:WatcherServiceExe was written" }
    $bytes[$at] = 2
    $bytes[$at + 1] = 0
    $tmp = "$twin.tmp"
    [IO.File]::WriteAllBytes($tmp, $bytes)
    [IO.File]::Move($tmp, $twin, $true)
    $true
}

# What an earlier failed run left in the staging directory never reaches bin.
function Clear-WatcherStaging {
    param([Parameter(Mandatory)][string] $Staging, $Log)
    if (-not (Test-Path -LiteralPath $Staging)) { return }
    Remove-Item -LiteralPath $Staging -Recurse -Force
    Write-WatcherLog $Log "removed the staging directory an earlier run left: $Staging"
}

# The swap, the registration, the start and the health check. Throws one line that says what failed and what runs now.
# Register: a script block that registers the task (enabled). Health: a script block, true when /api/health answered.
function Install-WatcherBinaries {
    param(
        [Parameter(Mandatory)][string] $Bin,
        [Parameter(Mandatory)][string] $Staging,
        [Parameter(Mandatory)][string] $Previous,
        [Parameter(Mandatory)][string] $TaskName,
        [Parameter(Mandatory)][string] $Marker,
        [Parameter(Mandatory)][hashtable] $Ops,
        [Parameter(Mandatory)][scriptblock] $Register,
        [Parameter(Mandatory)][scriptblock] $Health,
        $Log,
        [int] $TimeoutSec = 30,
        [int] $PollMs = 500
    )
    if (-not (Test-Path -LiteralPath (Join-Path $Staging $script:WatcherExe))) { throw "no $script:WatcherExe in $Staging; nothing was changed" }
    $hadTask = [bool](& $Ops.TaskExists $TaskName)
    $hadBin = Test-Path -LiteralPath $Bin -PathType Container
    $failed = "$Bin.failed"
    # A task found disabled (an install that was undone) stays disabled unless this run registers it.
    $mustEnable = $hadTask -and [bool](& $Ops.TaskEnabled $TaskName)
    $isDisabled = $false
    $swapped = $false
    try {
        try {
            # Before the downtime: the flush takes as long as the disk needs.
            [IO.File]::WriteAllText((Join-Path $Staging $script:WatcherUnverified), 'these binaries have not passed the health check yet')
            Sync-WatcherPath $Staging $Log
            if ($hadTask) {
                if ($mustEnable) { $isDisabled = $true; Disable-WatcherTask -TaskName $TaskName -Marker $Marker -Ops $Ops }
                $null = & $Ops.StopTask $TaskName
                Write-WatcherLog $Log "task '$TaskName' disabled and stopped: the downtime starts"
            }
            if ($hadBin) {
                $null = & $Ops.KillIn $Bin
                $busy = Wait-WatcherBinFree -Dir $Bin -Ops $Ops -TimeoutSec $TimeoutSec -PollMs $PollMs
                if ($busy) { throw "$Bin is still in use after $TimeoutSec s ($busy)" }
            }
            # A bin that never passed the health check is thrown away; bin.old, the last one that passed, stays.
            $keep = $hadBin -and (Test-WatcherUnverified $Bin) -and (Test-Path -LiteralPath $Previous -PathType Container)
            $aside = if ($keep) { $failed } else { $Previous }
            if ($hadBin) {
                if (Test-Path -LiteralPath $aside) { Remove-Item -LiteralPath $aside -Recurse -Force }
                $null = & $Ops.MoveDir $Bin $aside
            }
            try { $null = & $Ops.MoveDir $Staging $Bin }
            catch {
                $why = $_.Exception.Message
                if ($hadBin) { try { $null = & $Ops.MoveDir $aside $Bin } catch { $why += "; $aside could not be put back either: $($_.Exception.Message)" } }
                throw "$Staging could not be moved to $Bin ($why)"
            }
            $swapped = $true
            if ($keep) { try { Remove-Item -LiteralPath $failed -Recurse -Force } catch { Write-WatcherLog $Log "$failed was not removed: $($_.Exception.Message)" } }
            Write-WatcherLog $Log "swapped: $Staging is $Bin$(if (Test-Path -LiteralPath $Previous) { ", $(Get-WatcherPreviousName $Previous) wait(s) in $Previous" })"
            if ($isDisabled) { Enable-WatcherTask -TaskName $TaskName -Marker $Marker -Ops $Ops -Log $Log; $isDisabled = $false }
            $null = & $Register
            $mustEnable = $true
            $null = & $Ops.StartTask $TaskName
            if (-not (& $Health)) { throw 'the new version did not answer the health check' }
        }
        catch {
            $why = $_.Exception.Message
            $exists = [bool](& $Ops.TaskExists $TaskName)
            $wayBack = ''
            $now = if (-not $swapped) { if ($hadBin) { "nothing was swapped, the previous version is in $Bin" } else { 'nothing was installed' } }
            elseif (-not (Test-Path -LiteralPath $Previous -PathType Container)) { "there was no previous version to put back, the new one stays in $Bin" }
            else {
                try {
                    if ($exists -and (& $Ops.TaskEnabled $TaskName)) { $isDisabled = $true; $mustEnable = $true; Disable-WatcherTask -TaskName $TaskName -Marker $Marker -Ops $Ops }
                    if ($exists) { $null = & $Ops.StopTask $TaskName }
                    $null = & $Ops.KillIn $Bin
                    $busy = Wait-WatcherBinFree -Dir $Bin -Ops $Ops -TimeoutSec $TimeoutSec -PollMs $PollMs
                    if ($busy) { throw "$Bin is still in use after $TimeoutSec s ($busy)" }
                    if (Test-Path -LiteralPath $failed) { Remove-Item -LiteralPath $failed -Recurse -Force }
                    $null = & $Ops.MoveDir $Bin $failed
                    try { $null = & $Ops.MoveDir $Previous $Bin }
                    catch { $e = $_; $null = & $Ops.MoveDir $failed $Bin; throw $e }
                    try { Remove-Item -LiteralPath $failed -Recurse -Force } catch { Write-WatcherLog $Log "$failed was not removed: $($_.Exception.Message)" }
                    "the previous binaries are back in $Bin"
                }
                catch { $wayBack = $_.Exception.Message; "the way back failed too ($wayBack): the new version stays in $Bin, the previous binaries are in $Previous" }
            }
            # What is on disk has the last word: a second fault can leave no bin at all.
            $runnable = Test-Path -LiteralPath (Join-Path $Bin $script:WatcherExe)
            if (-not $runnable -and ($hadBin -or $swapped)) {
                $now = "$(if ($wayBack) { "the way back failed too ($wayBack): " })NO runnable exe is at $Bin; $(if (Test-Path -LiteralPath $Previous -PathType Container) { "the last version that ran is in ${Previous}: run the installer with -Apply again, it puts it back first (by hand: Move-Item -LiteralPath '$Previous' -Destination '$Bin')" } else { 'run the installer with -Apply again' })"
            }
            $run = ''
            if ($exists -and $mustEnable) {
                try {
                    if ($isDisabled) { Enable-WatcherTask -TaskName $TaskName -Marker $Marker -Ops $Ops -Log $Log; $isDisabled = $false }
                    if ($runnable) { $null = & $Ops.StartTask $TaskName; $run = "; the task '$TaskName' is enabled and started" }
                    else { $run = "; the task '$TaskName' is enabled and has nothing to run until then" }
                }
                catch { $run = "; the task '$TaskName' could not be started ($($_.Exception.Message))" }
            }
            throw "$why; $now$run"
        }
    }
    finally {
        # The last net: a watcher left disabled is dead through a power cut.
        if ($isDisabled -and $mustEnable) {
            # Started too: an interrupted run would otherwise leave up to 5 minutes without a watcher.
            try { Enable-WatcherTask -TaskName $TaskName -Marker $Marker -Ops $Ops -Log $Log; if (Test-Path -LiteralPath (Join-Path $Bin $script:WatcherExe)) { $null = & $Ops.StartTask $TaskName } } catch { Write-Warning "the task '$TaskName' is still DISABLED: $($_.Exception.Message). Run: Enable-ScheduledTask -TaskName '$TaskName' (the next install run does it: $Marker)" }
        }
    }
    # Passed: only now is bin the version to keep, and bin.old goes.
    try { Remove-Item -LiteralPath (Join-Path $Bin $script:WatcherUnverified) -Force }
    catch { Write-WatcherLog $Log "$Bin could not be marked as passed ($($_.Exception.Message)); $Previous is kept and the next install puts it back"; return }
    if (Test-Path -LiteralPath $Previous) {
        try { Remove-Item -LiteralPath $Previous -Recurse -Force; Write-WatcherLog $Log "removed the previous binaries $Previous" }
        catch { Write-WatcherLog $Log "the previous binaries were not removed ($($_.Exception.Message)); the next install removes $Previous" }
    }
}
