<#
test-update-run.ps1 - tools/update-run.ps1 and the install.ps1 it starts, as real child processes against temp data
directories (LOCALAPPDATA pointed at a temp folder for the child only). The release under test is the folder
tools/package.ps1 fills, with one line added to its libraries: it loads fakes for the operations of Get-WatcherSwapOps, the
health answer, the shortcuts, the broker and the wake task. Touches nothing outside its own temp directory.

No child can reach the real Task Scheduler, a missing fake included: install.ps1 and update-run.ps1 start behind a guard
that turns module auto-loading off (a fake function of a cmdlet's name is no protection: its module loads on first use and
wins) and refuses schtasks.exe and COM; the tasks have random names; and the definition of the installed task is compared
before and after.

A power loss is a hard kill of both processes before one step (each fake call, copy, move and removal is a step).
Real processes, because only a killed one shows what is left on the disk when no finally block runs.

  pwsh -NoProfile -File tools/test-update-run.ps1

Exit: 0 every case passed · 1 a case failed · 2 did not run.
#>
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$script:failed = 0
$script:passed = 0
function Check([string] $name, [bool] $ok, [string] $detail = '') {
    if ($ok) { $script:passed++ } else { $script:failed++; Write-Output "FAIL  $name $detail" }
}

# What replaces the machine. State = files in BW_FAKE; BW_CUT = the number of the step before which the power goes.
$fakes = @'
# Loaded again after each library: the real functions are kept once they are there.
$script:real ??= @{}
foreach ($n in 'Get-WatcherSwapOps', 'Sync-WatcherPath', 'Open-WatcherInstallLock', 'Test-WatcherInstalled') {
    $f = Get-Item "function:$n" -ErrorAction Ignore
    if ($f -and $f.Definition -notmatch 'Step-Fake') { $script:real[$n] = $f.ScriptBlock }
}
$script:fake = $env:BW_FAKE
$script:WatcherServiceTask = $env:BW_TASK
$script:WatcherUpdateTask = "$($env:BW_TASK)Update"
$script:WatcherWakeTask = "$($env:BW_TASK)Wake"
function Get-Flag([string] $n) { [IO.File]::Exists("$script:fake\$n") }
function Set-Flag([string] $n, [bool] $on) { if ($on) { [IO.File]::WriteAllText("$script:fake\$n", 'x') } else { [IO.File]::Delete("$script:fake\$n") } }
function Step-Fake([string] $name) {
    [IO.File]::AppendAllText("$script:fake\trace", "$name`n")
    if ($env:BW_CUT -and [IO.File]::ReadAllLines("$script:fake\trace").Count -eq [int] $env:BW_CUT) {
        [IO.File]::WriteAllText("$script:fake\cut", "$PID")
        $me = [Diagnostics.Process]::GetCurrentProcess()
        if ([Environment]::CommandLine -match 'install\.ps1') { (Get-Process -Id $PID).Parent.Kill() }
        $me.Kill()
        Start-Sleep -Seconds 60
    }
    if ($env:BW_FAIL -ceq $name) { throw "fake failure at $name" }
}
function Get-FakeTask([string] $n) { if ($n -ceq $script:WatcherServiceTask) { 'main' } elseif ($n -ceq $script:WatcherUpdateTask) { 'update' } else { throw "a task nobody faked: $n" } }
function Get-WatcherSwapOps {
    $o = @{
        TaskExists  = { param($n) Get-Flag "$(Get-FakeTask $n).exists" }
        TaskEnabled = { param($n) (Get-Flag "$(Get-FakeTask $n).exists") -and -not (Get-Flag "$(Get-FakeTask $n).disabled") }
        TaskRunning = { param($n) Get-Flag "$(Get-FakeTask $n).running" }
        DisableTask = { param($n) Step-Fake 'disable'; Set-Flag "$(Get-FakeTask $n).disabled" $true }
        EnableTask  = { param($n) Step-Fake 'enable'; Set-Flag "$(Get-FakeTask $n).disabled" $false }
        StopTask    = { param($n) Step-Fake 'stop'; Set-Flag "$(Get-FakeTask $n).running" $false }
        StartTask   = { param($n) Step-Fake "start-$(Get-FakeTask $n)"; if (-not (Get-Flag "$(Get-FakeTask $n).disabled")) { Set-Flag "$(Get-FakeTask $n).running" $true } }
        KillIn      = { param($d) Step-Fake 'kill' }
        ProcessesIn = { param($d) }
        Sleep       = { param($ms) }
        MoveDir     = { param($from, $to) Step-Fake 'move-dir'; [IO.Directory]::Move($from, $to) }
        GetSddl     = { param($n) [IO.File]::ReadAllText("$script:fake\sddl") }
        SetSddl     = { param($n, $s) Step-Fake 'rights'; [IO.File]::WriteAllText("$script:fake\sddl", $s) }
        RegisterTask = {
            param($Name, $Action, $Trigger, $Principal, $Settings, $Description)
            $t = Get-FakeTask $Name
            Step-Fake "register-$t"
            [IO.File]::WriteAllText("$script:fake\$t.exists", "$($Action.Execute) $($Action.Argument)")
            Set-Flag "$t.disabled" $false
        }
        RemoveTask  = { param($n) Step-Fake 'remove-update'; Set-Flag "$(Get-FakeTask $n).exists" $false }
        PortOwner   = { param($port) }
        Uptime      = { Step-Fake 'uptime'; [TimeSpan]::FromSeconds([double] $env:BW_UPTIME) }
    }
    # The one fake left out on purpose: the library's own registration.
    if ($env:BW_REAL_REGISTER) { $o.RegisterTask = (& $script:real['Get-WatcherSwapOps']).RegisterTask }
    $o
}
function Sync-WatcherPath { Step-Fake 'flush'; & $script:real['Sync-WatcherPath'] @args }
function Open-WatcherInstallLock { Step-Fake 'lock'; if ($env:BW_HANG_LOCK) { Start-Sleep -Seconds 600 }; if ($env:BW_LOCK) { return $null }; & $script:real['Open-WatcherInstallLock'] @args }
function Test-WatcherInstalled { Step-Fake 'installed?'; & $script:real['Test-WatcherInstalled'] @args }
function Copy-Item { Step-Fake 'copy'; Microsoft.PowerShell.Management\Copy-Item @args }
function Move-Item { Step-Fake 'move'; Microsoft.PowerShell.Management\Move-Item @args }
function Remove-Item { Step-Fake 'remove'; Microsoft.PowerShell.Management\Remove-Item @args }
# The real desktop and Start menu are never looked at: a shortcut is on the desktop, the user deleted the Start-menu one.
function Test-Path {
    # Independent of this PC's browsers.
    if ("$args" -match 'chrome\.exe|msedge\.exe') { return -not $env:BW_NO_BROWSER }
    if ("$args" -match 'Bluetti Watcher\.lnk') { return "$args" -match 'Desktop|desktop' -or "$args" -notmatch 'Start Menu' }
    Microsoft.PowerShell.Management\Test-Path @args
}
function Set-WatcherShortcut([string] $Path) { Step-Fake "shortcut $(if ($Path -match 'Start Menu') { 'start' } else { 'desktop' })" }
function Invoke-WatcherBrokerStep { Step-Fake 'BROKER'; @{ ok = $true; text = 'fake broker' } }
function Register-WatcherWakeTask { try { Step-Fake 'wake'; @{ ok = $true; text = 'fake wake task' } } catch { @{ ok = $false; text = "$_" } } }
function Wait-WatcherHealth([scriptblock] $Probe, [int] $TimeoutSec) {
    Step-Fake 'health'
    if ($env:BW_HANG) {
        $p = Start-Process ping.exe -ArgumentList '-n', '600', '127.0.0.1' -PassThru -WindowStyle Hidden
        [IO.File]::WriteAllText("$script:fake\hung", "$PID $($p.Id)")
        Start-Sleep -Seconds 600
    }
    if ($env:BW_FLOOD) { foreach ($i in 1..300) { Write-Host ('f' * 10000) } }
    [bool](& $Probe)
}
function Invoke-WebRequest { if ($env:BW_SICK) { throw 'connection refused' }; @{ StatusCode = 200 } }
'@

# Stands in for install.ps1 and update-run.ps1 and runs the real one beside it (<name>.real.ps1).
$guard = @'
$global:PSModuleAutoLoadingPreference = 'None'
Import-Module Microsoft.PowerShell.Management, Microsoft.PowerShell.Utility
function global:schtasks.exe { throw 'the test reached schtasks.exe' }
function global:New-Object { throw "the test reached New-Object $args" }
# Plain objects in place of the ScheduledTasks module's.
function global:New-ScheduledTaskAction($Execute, $Argument, $WorkingDirectory) { [pscustomobject]@{ Execute = $Execute; Argument = $Argument; WorkingDirectory = $WorkingDirectory } }
function global:New-ScheduledTaskTrigger { [pscustomobject]@{ Trigger = "$args" } }
function global:New-ScheduledTaskPrincipal { [pscustomobject]@{ Principal = "$args" } }
function global:New-ScheduledTaskSettingsSet { [pscustomobject]@{ ExecutionTimeLimit = ''; RestartCount = 0; RestartInterval = '' } }
& ($PSCommandPath -replace '\.ps1$', '.real.ps1') @args
$code = $LASTEXITCODE
# This process still lives, as the shell of someone who typed .\install.ps1 does.
if ($PSCommandPath -match 'install\.ps1$') { try { [IO.File]::Open("$env:LOCALAPPDATA\bluetti-watcher\install.lock", 'Open', 'ReadWrite', 'None').Dispose(); [IO.File]::WriteAllText("$env:BW_FAKE\lock-free", 'x') } catch { Write-Output "the lock is still held: $_" } }
exit $code
'@

$testTask = 'BwUpdateTest-' + [Guid]::NewGuid().ToString('N').Substring(0, 12)
# The tasks a leak would hit, as text: '' for one that is not there (a CI runner has none).
function Get-LiveTask { (@('BluettiWatcher', 'BluettiWatcherUpdate', $testTask, "${testTask}Update", "${testTask}Wake") | ForEach-Object { $x = (& schtasks.exe /query /tn $_ /xml 2>$null) -join "`n"; "$_=$(if ($LASTEXITCODE -eq 0) { $x })" }) -join "`n" }

try {
    $liveBefore = Get-LiveTask
    foreach ($f in 'update-run.ps1', 'package.ps1', 'swap.ps1') { if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot $f))) { throw "no $f" } }
    $base = Join-Path ([IO.Path]::GetTempPath()) ('bluetti-watcher-update-test-' + [Guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $base
    # A stand-in exe: the PE header New-WatcherServiceExe reads, and the version as its last byte.
    $exeBytes = { param([byte] $v) $b = [byte[]]::new(512); $b[0] = 0x4D; $b[1] = 0x5A; $b[0x3C] = 0x40; $b[0x40] = 0x50; $b[0x41] = 0x45; $b[511] = $v; , $b }
    $pkg = Join-Path $base 'dist\pkg'
    $null = New-Item -ItemType Directory -Path (Join-Path $pkg 'bin')
    [IO.File]::WriteAllBytes((Join-Path $pkg 'bin\BluettiWatcher.exe'), (& $exeBytes 2))
    $out = @(& pwsh -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'package.ps1') -Pkg $pkg -Version 2.2.1 -Ref v2.2.1 -Repository owner/name 2>&1 | ForEach-Object { "$_" })
    if ($LASTEXITCODE -ne 0) { throw "package.ps1 failed: $($out -join ' / ')" }
}
catch { Write-Output "test-update-run: COULD NOT RUN: $($_.Exception.Message)"; exit 2 }

# One case: a fresh data directory with version 1 installed and running and the request for 2.2.1, then its runs in order.
# Case: Name; Runs = one hashtable of environment variables per run (BW_CUT = a power loss, after which Windows has just
# started); Request = the changes to request.json ($null = none); Before = a script block given the data directory and the
# fake state's folder; Args = update-run.ps1's own. -> the state after each run.
$runCase = {
    param([hashtable] $Case, [string] $Base, [string] $Pkg, [byte[]] $OldExe, [string] $Fakes, [string] $Guard, [string] $TaskName)
    $ErrorActionPreference = 'Stop'
    $dir = Join-Path $Base ('case-' + [Guid]::NewGuid().ToString('N'))
    $root = Join-Path $dir 'bluetti-watcher'
    $fake = Join-Path $dir 'fake'
    $to = Join-Path $root 'update\2.2.1\pkg'
    foreach ($d in $fake, (Join-Path $root 'bin'), (Split-Path $to)) { $null = [IO.Directory]::CreateDirectory($d) }
    Copy-Item -LiteralPath $Pkg -Destination $to -Recurse
    [IO.File]::WriteAllText((Join-Path $to 'tools\fakes.ps1'), $Fakes)
    # Every library install.ps1 loads ends with the fakes: the last definition of a function wins.
    foreach ($f in 'swap', 'wake-task', 'broker-task', 'shortcut') { [IO.File]::AppendAllText((Join-Path $to "tools\$f.ps1"), "`n. (Join-Path `$PSScriptRoot 'fakes.ps1')`n") }
    foreach ($f in 'install', 'tools\update-run') {
        [IO.File]::Move((Join-Path $to "$f.ps1"), (Join-Path $to "$f.real.ps1"))
        [IO.File]::WriteAllText((Join-Path $to "$f.ps1"), $Guard)
    }
    foreach ($n in 'BluettiWatcher.exe', 'BluettiWatcherService.exe') { [IO.File]::WriteAllBytes((Join-Path $root "bin\$n"), $OldExe) }
    [IO.File]::WriteAllText((Join-Path $root 'config.json'), '{}')
    foreach ($n in 'main.exists', 'main.running', 'update.exists') { [IO.File]::WriteAllText((Join-Path $fake $n), 'x') }
    # What an elevated shell leaves: the user may only read.
    [IO.File]::WriteAllText((Join-Path $fake 'sddl'), 'D:(A;;FA;;;BA)(A;;FA;;;SY)(A;;FR;;;S-1-5-21-1-2-3-1001)')
    $request = [ordered]@{ version = '2.2.1'; from = '2.2.0'; port = 18999; auto = $false; requestedAt = [DateTimeOffset]::UtcNow.ToString('o') }
    if ($Case.ContainsKey('Request')) { if ($null -eq $Case.Request) { $request = $null } else { foreach ($k in $Case.Request.Keys) { $request[$k] = $Case.Request[$k] } } }
    if ($request) { [IO.File]::WriteAllText((Join-Path $root 'update\request.json'), ($request | ConvertTo-Json -Compress)) }
    $held = if ($Case.Before) { & ([scriptblock]::Create($Case.Before)) $root $fake }
    $uptime = '86400'
    $states = foreach ($run in $Case.Runs) {
        foreach ($n in 'trace', 'cut') { [IO.File]::Delete((Join-Path $fake $n)) }
        $psi = [Diagnostics.ProcessStartInfo]::new([Environment]::ProcessPath)
        foreach ($a in @('-NoProfile', '-NonInteractive', '-File', (Join-Path $to 'tools\update-run.ps1')) + @($Case.Args | Where-Object { $_ })) { $psi.ArgumentList.Add($a) }
        $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
        $psi.Environment['LOCALAPPDATA'] = $dir
        $psi.Environment['BW_FAKE'] = $fake
        $psi.Environment['BW_UPTIME'] = $uptime
        $psi.Environment['BW_TASK'] = $TaskName
        foreach ($k in $run.Keys) { $psi.Environment[$k] = "$($run[$k])" }
        $p = [Diagnostics.Process]::Start($psi)
        $text = $p.StandardOutput.ReadToEndAsync(); $err = $p.StandardError.ReadToEndAsync()
        $ended = $p.WaitForExit(120000)
        if (-not $ended) { $p.Kill($true) }
        $p.WaitForExit()
        $cut = Join-Path $fake 'cut'
        $wasCut = [IO.File]::Exists($cut)
        if ($wasCut) {
            # Both processes are gone before the next run, as after a real one; the service stopped with the PC.
            $dead = Get-Process -Id ([int][IO.File]::ReadAllText($cut)) -ErrorAction Ignore
            if ($dead) { $null = $dead.WaitForExit(20000) }
            [IO.File]::Delete((Join-Path $fake 'main.running'))
            $uptime = '0'
        }
        $bin = Join-Path $root 'bin'
        $exe = Join-Path $bin 'BluettiWatcher.exe'
        $read = { param($f) if ([IO.File]::Exists($f)) { [IO.File]::ReadAllText($f) } }
        $result = & $read (Join-Path $root 'update\result.json')
        @{
            Ended   = $ended
            Code    = $p.ExitCode
            Cut     = $wasCut
            Exe     = if ([IO.File]::Exists($exe)) { $b = [IO.File]::ReadAllBytes($exe); if ($b.Length -eq 512) { [int] $b[511] } else { -1 } } else { 0 }
            Twin    = [IO.File]::Exists((Join-Path $bin 'BluettiWatcherService.exe'))
            Passed  = -not [IO.File]::Exists((Join-Path $bin '.unverified'))
            Enabled = [IO.File]::Exists((Join-Path $fake 'main.exists')) -and -not [IO.File]::Exists((Join-Path $fake 'main.disabled'))
            Running = [IO.File]::Exists((Join-Path $fake 'main.running'))
            Update  = & $read (Join-Path $fake 'update.exists')
            Marker  = [IO.File]::Exists((Join-Path $root 'installer-disabled-task'))
            Sddl    = & $read (Join-Path $fake 'sddl')
            Scripts = [IO.File]::Exists((Join-Path $root 'power-mode\power-mode.ps1'))
            Result  = if ($result) { $result | ConvertFrom-Json -AsHashtable }
            Request = [IO.File]::Exists((Join-Path $root 'update\request.json'))
            Pending = [IO.File]::Exists((Join-Path $root 'update\running.json'))
            Trace   = @(if ([IO.File]::Exists((Join-Path $fake 'trace'))) { [IO.File]::ReadAllLines((Join-Path $fake 'trace')) })
            Hung    = & $read (Join-Path $fake 'hung')
            LogSize = if ([IO.File]::Exists((Join-Path $root 'update.log'))) { [IO.FileInfo]::new((Join-Path $root 'update.log')).Length } else { 0 }
            LockFree = [IO.File]::Exists((Join-Path $fake 'lock-free'))
            Log     = if ([IO.File]::Exists((Join-Path $root 'update.log'))) { $l = [IO.File]::ReadAllText((Join-Path $root 'update.log')); $l.Substring([Math]::Max(0, $l.Length - 20000)) }
            Text    = $text.Result + $err.Result
        }
    }
    if ($held -is [IDisposable]) { $held.Dispose() }
    @{ Name = $Case.Name; States = @($states) }
}
function Invoke-Cases([hashtable[]] $Cases) {
    $runner = $runCase.ToString()
    $old = & $exeBytes 1
    $Cases | ForEach-Object -ThrottleLimit 8 -Parallel {
        try { & ([scriptblock]::Create($using:runner)) $_ $using:base $using:pkg $using:old $using:fakes $using:guard $using:testTask } catch { @{ Name = $_.Name; Error = "$_ at $($_.InvocationInfo.ScriptLineNumber)" } }
    }
}
function Show($s) { "exe=$($s.Exe) passed=$($s.Passed) enabled=$($s.Enabled) running=$($s.Running) update=$([bool]$s.Update) marker=$($s.Marker) code=$($s.Code) result=$($s.Result | ConvertTo-Json -Compress) trace=$($s.Trace -join '|')`n$($s.Text)" }
function Test-Verdict($s, [string] $outcome, $reason, $warning = $null) {
    $s.Result -and $s.Result.outcome -ceq $outcome -and $s.Result.reason -ceq $reason -and $s.Result.warning -ceq $warning -and $s.Result.from -ceq '2.2.0' -and $s.Result.to -ceq '2.2.1'
}
# Over: a whole exe that passed runs, its task is enabled and started, the temporary task and everything of the run are gone.
function Test-Over($s, [int] $exe) { $s.Ended -and $s.Code -eq 0 -and $s.Exe -eq $exe -and $s.Twin -and $s.Passed -and $s.Enabled -and $s.Running -and -not $s.Update -and -not $s.Marker -and -not $s.Request -and -not $s.Pending }

try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $base 'dist\bluetti-watcher-2.2.1-win-x64.zip'))
    try { $names = @($zip.Entries | ForEach-Object { $_.FullName.Replace('\', '/') }) } finally { $zip.Dispose() }
    Check 'package: the zip holds update-run.ps1 beside the tools it loads' (-not ('install.ps1', 'tools/update-run.ps1', 'tools/swap.ps1', 'tools/wake-task.ps1' | Where-Object { $_ -notin $names })) ($names -join ' ')

    $ago = { param([int] $min) [DateTimeOffset]::UtcNow.AddMinutes(-$min).ToString('o') }
    $repairOnly = @{ Request = $null }
    $cases = @(
        @{ Name = 'good'; Runs = @(@{}) }
        @{ Name = 'repair'; Runs = @(@{}) } + $repairOnly
        @{ Name = 'sick'; Runs = @(@{ BW_SICK = 1 }) }
        @{ Name = 'wake fails'; Runs = @(@{ BW_FAIL = 'wake' }) }
        @{ Name = 'rights fail'; Runs = @(@{ BW_FAIL = 'rights' }) }
        @{ Name = 'power-mode copy fails'; Runs = @(@{ BW_FAIL = 'move' }) }
        @{ Name = 'register fails'; Runs = @(@{ BW_FAIL = 'register-main' }) }
        @{ Name = 'hung'; Runs = @(@{ BW_HANG = 1 }, @{}); Args = @('-LimitSec', '12') }
        @{ Name = 'no browser'; Runs = @(@{ BW_NO_BROWSER = 1 }) }
        @{ Name = 'stale'; Runs = @(@{}); Request = @{ requestedAt = (& $ago 11) } }
        @{ Name = 'from the future'; Runs = @(@{}); Request = @{ requestedAt = (& $ago -5) } }
        @{ Name = 'older than the start of Windows'; Runs = @(@{ BW_UPTIME = 30 }); Request = @{ requestedAt = (& $ago 2) } }
        @{ Name = 'stale, lock held then free'; Runs = @(@{ BW_LOCK = 1 }, @{}); Request = @{ requestedAt = (& $ago 11) } }
        @{ Name = 'stale, hung during repair'; Runs = @(@{ BW_HANG_LOCK = 1 }, @{}); Args = @('-LimitSec', '3'); Request = @{ requestedAt = (& $ago 11) } }
        @{ Name = 'stale, cut during repair'; Runs = @(@{ BW_CUT = 4 }, @{}); Request = @{ requestedAt = (& $ago 11) } }
        @{ Name = 'stale, already installed while locked'; Runs = @(@{ BW_LOCK = 1 }, @{}); Request = @{ requestedAt = (& $ago 11) }; Before = 'param($root, $fake) Copy-Item -LiteralPath "$root\update\2.2.1\pkg\bin\BluettiWatcher.exe" -Destination "$root\bin\BluettiWatcher.exe" -Force' }
        @{ Name = 'bad port'; Runs = @(@{}); Request = @{ port = 0 } }
        @{ Name = 'another version'; Runs = @(@{}); Request = @{ version = '2.2.2' } }
        @{ Name = 'lock held'; Runs = @(@{}); Before = 'param($root, $fake) [IO.File]::Open((Join-Path $root "install.lock"), "OpenOrCreate", "ReadWrite", "None")' }
        @{ Name = 'repair, lock held'; Runs = @(@{}); Before = 'param($root, $fake) [IO.File]::Open((Join-Path $root "install.lock"), "OpenOrCreate", "ReadWrite", "None")' } + $repairOnly
        @{ Name = 'disabled, no marker'; Runs = @(@{}); Before = 'param($root, $fake) [IO.File]::WriteAllText("$fake\main.disabled", "x")' } + $repairOnly
        @{ Name = 'no task'; Runs = @(@{}); Before = 'param($root, $fake) [IO.File]::Delete("$fake\main.exists")' } + $repairOnly
        @{ Name = 'flood'; Runs = @(@{ BW_FLOOD = 1 }); Before = 'param($root, $fake) [IO.File]::WriteAllText("$root\update.log", "o" * 1500000)' }
        @{ Name = 'no fake registration'; Runs = @(@{ BW_REAL_REGISTER = 1 }) }
        @{ Name = 'register, no fake registration'; Runs = @(@{ BW_REAL_REGISTER = 1 }); Args = @('-Register'); Before = 'param($root, $fake) [IO.File]::Delete("$fake\update.exists")' }
        @{ Name = 'register'; Runs = @(@{}); Args = @('-Register'); Before = 'param($root, $fake) [IO.File]::Delete("$fake\update.exists")' }
        @{ Name = 'register, no request'; Runs = @(@{}); Args = @('-Register'); Before = 'param($root, $fake) [IO.File]::Delete("$fake\update.exists")' } + $repairOnly
        @{ Name = 'register, refused'; Runs = @(@{ BW_FAIL = 'register-update' }); Args = @('-Register'); Before = 'param($root, $fake) [IO.File]::Delete("$fake\update.exists")' }
        @{ Name = 'register, no start'; Runs = @(@{ BW_FAIL = 'start-update' }); Args = @('-Register'); Before = 'param($root, $fake) [IO.File]::Delete("$fake\update.exists")' }
    )
    $r = @{}
    foreach ($c in Invoke-Cases $cases) { if ($c.Error) { Check "case $($c.Name)" $false $c.Error; $r[$c.Name] = @(@{}, @{}) } else { $r[$c.Name] = $c.States } }

    $s = $r['good'][0]
    Check 'good: the new version runs, the update is over' (Test-Over $s 2) (Show $s)
    Check 'good: the installer let the lock go at its end, not at the end of its process' $s.LockFree (Show $s)
    Check 'good: updated' (Test-Verdict $s 'updated' $null) (Show $s)
    Check 'good: the power-mode scripts and the rights follow' ($s.Scripts -and $s.Sddl -cmatch '^D:P\(A;;FA;;;BA\)\(A;;FA;;;SY\)\(A;;FA;;;S-1-5-21-[\d-]+\)$') (Show $s)
    Check 'unattended: no broker step, only the shortcut that exists is written' ($s.Trace -cnotcontains 'BROKER' -and @($s.Trace -match '^shortcut') -join ',' -ceq 'shortcut desktop') (Show $s)
    $last = [Array]::LastIndexOf([string[]] $s.Trace, 'flush')
    Check 'good: the temporary task goes last, after the result' ($s.Trace[-1] -ceq 'remove-update' -and $last -gt [Array]::IndexOf([string[]] $s.Trace, 'installed?')) (Show $s)

    $s = $r['no browser'][0]
    Check 'unattended: no Chrome or Edge is no blocker, no shortcut is written' ((Test-Over $s 2) -and -not ($s.Trace -match '^shortcut')) (Show $s)

    $s = $r['sick'][0]
    Check 'health failure: the previous version runs again, the update is over' (Test-Over $s 1) (Show $s)
    Check 'health failure: rolled back, the reason named' (Test-Verdict $s 'rolled-back' 'health') (Show $s)

    foreach ($n in 'wake fails', 'rights fail', 'power-mode copy fails') {
        $s = $r[$n][0]
        Check "later step fails ($n): the new version stays" (Test-Over $s 2) (Show $s)
        Check "later step fails ($n): updated with a warning" (Test-Verdict $s 'updated' $null 'step-failed') (Show $s)
    }
    $s = $r['register fails'][0]
    Check 'a step before the health check fails: the previous version runs again' ((Test-Over $s 1) -and (Test-Verdict $s 'rolled-back' 'installer-failed')) (Show $s)

    $s = $r['hung'][0]
    Check 'hung installer: ended at the limit with what it started, the temporary task stays' ($s.Code -eq 1 -and $s.Update -and $s.Hung -and -not $s.Result -and -not (Get-Process -Id ($s.Hung -split ' ') -ErrorAction Ignore)) (Show $s)
    $s = $r['hung'][1]
    Check 'hung installer: the next run puts the previous version back' ((Test-Over $s 1) -and (Test-Verdict $s 'repaired' 'hung')) (Show $s)

    foreach ($n in 'stale', 'from the future', 'older than the start of Windows') {
        $s = $r[$n][0]
        Check "request ${n}: removed, nothing installed" ((Test-Over $s 1) -and (Test-Verdict $s 'unchanged' 'interrupted') -and $s.Trace -cnotcontains 'move-dir') (Show $s)
    }
    $s = $r['stale, lock held then free'][0]
    Check 'stale request, lock held: temporary task stays for the next run' ($s.Code -eq 1 -and $s.Update -and -not $s.Result -and $s.Pending) (Show $s)
    $s = $r['stale, lock held then free'][1]
    Check 'stale request, lock freed: still unchanged/interrupted, never repaired' ((Test-Over $s 1) -and (Test-Verdict $s 'unchanged' 'interrupted') -and $s.Trace -cnotcontains 'move-dir') (Show $s)
    $s = $r['stale, hung during repair'][0]
    Check 'stale request, hung repair: ended at the limit, temporary task stays' ($s.Code -eq 1 -and $s.Update -and -not $s.Result -and $s.Pending) (Show $s)
    $s = $r['stale, hung during repair'][1]
    Check 'stale request, hung repair: next run keeps unchanged/interrupted, never hung' ((Test-Over $s 1) -and (Test-Verdict $s 'unchanged' 'interrupted')) (Show $s)
    $s = $r['stale, cut during repair'][0]
    Check 'stale request, cut during repair: the PC was cut after request was moved' ($s.Cut -and -not $s.Request -and $s.Pending) (Show $s)
    $s = $r['stale, cut during repair'][1]
    Check 'stale request, cut during repair: next run still reports unchanged/interrupted' ((Test-Over $s 1) -and (Test-Verdict $s 'unchanged' 'interrupted')) (Show $s)
    $s = $r['stale, already installed while locked'][0]
    Check 'stale request, already installed while locked: waits while lock is held' ($s.Code -eq 1 -and $s.Update -and -not $s.Result) (Show $s)
    $s = $r['stale, already installed while locked'][1]
    Check 'stale request, already installed while locked: next run reports updated' ((Test-Over $s 2) -and (Test-Verdict $s 'updated' $null)) (Show $s)
    $s = $r['bad port'][0]
    Check 'request with a bad port: removed, nothing installed' ((Test-Over $s 1) -and -not $s.Result -and $s.Trace -cnotcontains 'move-dir') (Show $s)
    $s = $r['another version'][0]
    Check 'request for another version: left alone, nothing installed' ($s.Exe -eq 1 -and $s.Request -and -not $s.Result -and $s.Trace -cnotcontains 'move-dir') (Show $s)

    $s = $r['lock held'][0]
    Check 'another install run at work: nothing swapped, said' ((Test-Over $s 1) -and (Test-Verdict $s 'unchanged' 'installer-failed') -and $s.Trace -cnotcontains 'move-dir') (Show $s)
    $s = $r['repair, lock held'][0]
    Check 'repair, another install run at work: the temporary task stays for the next run' ($s.Code -eq 1 -and $s.Update -and -not $s.Result) (Show $s)
    $s = $r['repair'][0]
    Check 'nothing to repair: the temporary task goes, no result' ((Test-Over $s 1) -and -not $s.Result) (Show $s)
    $s = $r['disabled, no marker'][0]
    Check 'repair: a disabled task is enabled and started, its marker lost or not' (Test-Over $s 1) (Show $s)
    $s = $r['no task'][0]
    Check 'repair: a missing task is registered again' (Test-Over $s 1) (Show $s)
    $s = $r['flood'][0]
    Check 'log: an old one over 1 MB is dropped, the installer adds at most 1 MB' ((Test-Over $s 2) -and $s.LogSize -gt 500000 -and $s.LogSize -lt 1200000) "$($s.LogSize)"

    $s = $r['register'][0]
    Check 'register: the task runs this script without a window, started, the request untouched' ($s.Code -eq 0 -and $s.Update -match '\\conhost\.exe --headless ".+\\pwsh\.exe" -NoProfile -NonInteractive -File ".+\\update\\2\.2\.1\\pkg\\tools\\update-run\.real\.ps1"$' -and $s.Trace[-1] -ceq 'start-update' -and $s.Request) (Show $s)
    Check 'register: the release is on the disk first' ($s.Trace[0] -ceq 'flush' -and $s.Trace[-2] -ceq 'register-update') (Show $s)
    $s = $r['register, no request'][0]
    Check 'register: refused without a request' ($s.Code -eq 1 -and -not $s.Update -and $s.Text -match 'REFUSED') (Show $s)
    $s = $r['register, refused'][0]
    Check 'register: the scheduler refuses, exit 1' ($s.Code -eq 1 -and -not $s.Update -and $s.Text -match 'REFUSED') (Show $s)
    $s = $r['register, no start'][0]
    Check 'register: a task that did not start is removed again' ($s.Code -eq 1 -and -not $s.Update) (Show $s)

    # A registration nobody faked is an unknown command, in the installer and in the supervisor.
    $unknown = "The term 'Register-ScheduledTask' is not recognized"
    $s = $r['no fake registration'][0]
    Check 'guard: a missing fake ends in an error in install.ps1, nothing registered' ($s.Log.Contains($unknown) -and (Test-Over $s 1) -and (Test-Verdict $s 'rolled-back' 'installer-failed')) (Show $s)
    $s = $r['register, no fake registration'][0]
    Check 'guard: a missing fake ends in an error in update-run.ps1, nothing registered' ($s.Code -eq 1 -and $s.Text.Contains($unknown) -and -not $s.Update) (Show $s)
    if ((Get-LiveTask) -cne $liveBefore) { throw 'a real scheduled task changed: no further case runs' }

    # ---- the power goes before every step of an update, once and twice in a row; the second time at a step of the repair,
    # another one each time
    $steps = $r['good'][0].Trace.Count
    $repairSteps = 12
    Check 'cut at every step: the update has the steps this walks through' ($steps -ge 20) "$steps"
    $cuts = foreach ($n in 1..$steps) {
        @{ Name = "$n"; Runs = @(@{ BW_CUT = $n }, @{}) }
        @{ Name = "$n, then $($n % $repairSteps + 1)"; Runs = @(@{ BW_CUT = $n }, @{ BW_CUT = $n % $repairSteps + 1 }, @{}) }
    }
    $seen = @{}
    $secondCuts = 0
    foreach ($c in Invoke-Cases $cuts) {
        if ($c.Error) { Check "cut at every step: $($c.Name)" $false $c.Error; continue }
        $first = $c.States[0]; $s = $c.States[-1]
        if ($c.States.Count -eq 3 -and $c.States[1].Cut) { $secondCuts++ }
        $why = "$(($c.States | ForEach-Object { Show $_ }) -join "`n---`n")"
        Check "cut at every step: before $($c.Name) ($($first.Trace[-1])): the PC was cut" $first.Cut $why
        Check "cut at every step: before $($c.Name) ($($first.Trace[-1])): a version that passed runs, the update is over" ((Test-Over $s 1) -or (Test-Over $s 2)) $why
        # The new version only when it had passed the health check before the cut; no run after it swaps one in.
        $verdict = if ($s.Exe -eq 2) { (Test-Verdict $s 'updated' $null) -and $s.Scripts } else { (Test-Verdict $s 'repaired' 'interrupted') -or (Test-Verdict $s 'unchanged' 'interrupted') }
        Check "cut at every step: before $($c.Name) ($($first.Trace[-1])): the result says what runs" ([bool] $verdict) $why
        $seen["$($s.Exe) $($s.Result.outcome)"] = $true
    }
    Check 'cut at every step: every end was seen' (($seen.Keys | Sort-Object) -join ', ' -ceq '1 repaired, 1 unchanged, 2 updated') (($seen.Keys | Sort-Object) -join ', ')
    Check 'cut at every step: the second cut hit too' ($secondCuts -ge $steps / 2) "$secondCuts of $steps"
}
catch {
    Write-Output "FAIL  unexpected: $($_.Exception.Message) at $($_.InvocationInfo.ScriptLineNumber)"
    $script:failed++
}
finally {
    $liveAfter = Get-LiveTask
    Check 'guard: THE REAL SCHEDULED TASKS ARE AS THEY WERE, none was created' ($liveAfter -ceq $liveBefore) "`nbefore:`n$liveBefore`nafter:`n$liveAfter"
    Remove-Item -LiteralPath $base -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Output "test-update-run: $script:passed passed, $script:failed failed"
if ($script:failed -gt 0) { exit 1 }
if ($script:passed -eq 0) { exit 2 }
exit 0
