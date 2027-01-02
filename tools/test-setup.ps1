<#
test-setup.ps1 - Setup.exe and the release zip for real: installed, updated, cut, repaired and removed. PowerShell: it
drives the Task Scheduler and is glue around the programs under test. ci.yml and release.yml run it on a fresh runner.

  pwsh -NoProfile -File tools/test-setup.ps1 -Setup <setup.exe> -Zip <release zip> -Version X.Y.Z [-OldZip <2.2.0 zip>]

ONLY on a clean machine: it installs under the product's own names and deletes the installation between its cases. It
refuses (exit 2, nothing changed) unless CI is set and neither the logon task BluettiWatcher nor
%LOCALAPPDATA%\bluetti-watcher exists.

What it proves, each case from a machine without the product:
  clean        a silent Setup.exe: the service answers with the version, the installed exes are the zip's, byte for byte
  upgrade      over an installed 2.2.0 with a port of its own, a config and history: all of them stay
  hand-over    a running 2.2.0 whose state, request and package are as its update button leaves them starts
               tools\update-run.ps1 of the zip. Not driven: the download and its signature (the release is not signed yet)
  cut          Setup.exe and all it started killed while the logon task is disabled, then --install --repair, then Setup
  downgrade    over a newer version Setup.exe ends with 7 and the exe with 5; that version stays and no entry is written
  taken port   another program listens on the port: Setup.exe ends with 7 and installs nothing; once it is free, it installs
  two at once  an install while another one works is refused; two Setup.exe together leave one good installation
  uninstall    from the entry in Settings > Apps, data kept; installed again; --uninstall --delete-data

Setup.exe and the exes of the zip are started with a PATH that finds no pwsh and no powershell. The service itself gets the
PATH of the user from the Task Scheduler, not this one. 2.2.0 is installed with -Unattended: no admin broker, no shortcuts.
The cases need a logon task that starts in an interactive session (the service refuses session 0). Where none does, each is
printed as "not run". Waits end on a state that is looked for, never after a fixed time; their limits only end a hang.

Exit: 0 every case passed · 1 a case failed · 2 did not run, or a case was not run.
#>
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'a throwaway machine, checked at the start')]
param(
    [string] $Setup,
    [string] $Zip,
    [string] $Version,
    [string] $OldZip
)
$ErrorActionPreference = 'Stop'
# Exit codes are read, never thrown on.
$PSNativeCommandUseErrorActionPreference = $false
Set-StrictMode -Version 3.0

# The folder Windows names, as the exe finds it.
$data = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'bluetti-watcher'
$bin = Join-Path $data 'bin'
$mainTask = 'BluettiWatcher'
$wakeTask = 'BluettiWatcherWake'
$updateTask = 'BluettiWatcherUpdate'
$tasks = $mainTask, $wakeTask, $updateTask
$exeNames = 'BluettiWatcher.exe', 'BluettiWatcherService.exe'
$marker = Join-Path $data 'installer-disabled-task'
$oldVersion = '2.2.0'
$oldUrl = "https://github.com/vitaliy-shatskiy/bluetti-watcher/releases/download/v$oldVersion/bluetti-watcher-$oldVersion-win-x64.zip"
$oldSha256 = 'd6f3e8a294841b23c9f83f5123b51cfa17eb4ce758d3e2ff63cf41ddadb31c4d'
$defaultPort = 18940
$customPort = 18957
# A hang's limit, seconds: several times what the step takes on a slow runner.
$stepLimit = 300

# ---- may it run here: read only, before anything else
function Get-Refusal {
    if (-not $env:CI) { 'CI is not set: this is not a throwaway machine' }
    try { $null = Get-ScheduledTask -TaskName $mainTask -ErrorAction Stop; "the logon task $mainTask exists" }
    catch { if ("$($_.CategoryInfo.Category)" -ne 'ObjectNotFound') { "the Task Scheduler cannot be asked for ${mainTask}: $($_.Exception.Message)" } }
    if (Test-Path -LiteralPath $data) { "$data exists" }
    # The scripts of 2.2.0 go by the variable.
    if ((Join-Path "$env:LOCALAPPDATA" 'bluetti-watcher') -ne $data) { "LOCALAPPDATA is '$env:LOCALAPPDATA', not the folder Windows names" }
}
$script:cleanMachine = $false
try { $refusal = @(Get-Refusal) } catch { $refusal = @("the machine cannot be judged: $($_.Exception.Message)") }
if ($refusal) { Write-Output "test-setup: REFUSED, nothing was changed: $($refusal -join '; ')"; exit 2 }
$script:cleanMachine = $true

function Write-Line([string] $Text) { Write-Information $Text -InformationAction Continue }
function Assert-That([bool] $Ok, [string] $Text) { if (-not $Ok) { throw $Text } }

# Until the probe answers true; throws at the limit, with what the probe's state is when $Detail is given.
function Wait-Until([string] $What, [scriptblock] $Probe, [int] $LimitSec = $stepLimit, [int] $PollMs = 500, [scriptblock] $Detail = { '' }) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (-not (& $Probe)) {
        if ($clock.Elapsed.TotalSeconds -gt $LimitSec) { throw "not within $LimitSec s: $What $(& $Detail)" }
        Start-Sleep -Milliseconds $PollMs
    }
}

# ---- programs
# PATH without the folders that hold a PowerShell.
function Get-ShellFreePath([string] $Path) {
    @($Path -split ';' | Where-Object { $_ -and -not (Test-Path -LiteralPath (Join-Path $_ 'pwsh.exe')) -and -not (Test-Path -LiteralPath (Join-Path $_ 'powershell.exe')) }) -join ';'
}

$script:started = [Collections.Generic.List[Diagnostics.Process]]::new()
function Start-Program([string] $File, [string[]] $Arguments = @(), [switch] $KeepPath) {
    $start = [Diagnostics.ProcessStartInfo]::new($File)
    foreach ($a in $Arguments) { $start.ArgumentList.Add($a) }
    $start.WorkingDirectory = $work
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    if (-not $KeepPath) { $start.Environment['PATH'] = Get-ShellFreePath $env:PATH }
    $process = [Diagnostics.Process]::Start($start)
    $script:started.Add($process)
    $process
}

# The exit code; a program past the limit is ended with all it started, and that is a failure.
function Wait-Program([Diagnostics.Process] $Process, [string] $What) {
    if (-not $Process.WaitForExit($stepLimit * 1000)) { $Process.Kill($true); throw "$What did not end within $stepLimit s" }
    $Process.ExitCode
}
function Invoke-Program([string] $File, [string[]] $Arguments = @(), [switch] $KeepPath) {
    $code = Wait-Program (Start-Program $File $Arguments -KeepPath:$KeepPath) "$File $Arguments"
    Write-Line "      $(Split-Path $File -Leaf) $($Arguments -join ' '): exit $code"
    $code
}

$script:setups = 0
function Start-Setup {
    $script:setups++
    Start-Program $Setup @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$(Join-Path $work "setup-$script:setups.log")")
}
function Invoke-Setup {
    $code = Wait-Program (Start-Setup) 'Setup.exe'
    Assert-That ($code -eq 0) "Setup.exe ended with exit code $code"
    # A step that failed after the swap is a warning: Setup.exe ends with 0 all the same.
    $warned = @(Get-Content -LiteralPath (Join-Path $work "setup-$script:setups.log") | Where-Object { $_ -match '\[warning\]' })
    Assert-That (-not $warned) "Setup.exe warns: $($warned -join '; ')"
}
# A Setup.exe that must install nothing, and say the exe's line that matches $Reason.
function Assert-SetupRefused([string] $Reason) {
    $code = Wait-Program (Start-Setup) 'Setup.exe'
    Assert-That ($code -eq 7) "Setup.exe ended with exit code $code, not 7"
    $said = @(Get-Content -LiteralPath (Join-Path $work "setup-$script:setups.log") | Where-Object { $_ -match $Reason })
    Assert-That ($said.Count -gt 0) "the log of Setup.exe has no line '$Reason'"
    Write-Line "      refused: $($said[0].Trim())"
    Assert-That (-not (Get-AppsEntry)) 'Setup.exe wrote its entry in Settings > Apps'
    Assert-That (-not (Get-Task $mainTask)) "the task $mainTask was registered"
}

# ---- what is installed
function Get-Health([int] $Port) {
    try { Invoke-RestMethod -Uri "http://127.0.0.1:$Port/api/health" -TimeoutSec 5 -NoProxy } catch { $null }   # not yet, or no more
}
function Get-Task([string] $Name) { Get-ScheduledTask -TaskName $Name -ErrorAction SilentlyContinue }
function Get-Sha([string] $Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }
function Get-AppsEntry {
    Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall' -ErrorAction SilentlyContinue |
        ForEach-Object { Get-ItemProperty -LiteralPath $_.PSPath } | Where-Object { $_.PSObject.Properties['DisplayName'] -and $_.DisplayName -like 'Bluetti Watcher*' } | Select-Object -First 1
}

# A finished installation of the version whose unpacked release is $From, on that port.
function Assert-Installed([string] $Expected, [string] $From, [int] $Port) {
    $script:seen = $null
    Wait-Until "version $Expected on port $Port" { $script:seen = Get-Health $Port; $script:seen -and $script:seen.version -ceq "$Expected.0" } -Detail { "(the last answer: $(if ($script:seen) { $script:seen.version } else { 'none' }))" }
    # No station is chosen on this machine, and the service says so; anything else it complains of is a failure.
    Assert-That ($script:seen.ok -or "$($script:seen.problem)" -like 'mac is not set:*') "the service says $($script:seen.problem)"
    foreach ($n in $exeNames) {
        # The zip of 2.2.0 has no twin: its installer wrote it.
        $source = Join-Path $From "bin\$n"
        if (Test-Path -LiteralPath $source) { Assert-That ((Get-Sha (Join-Path $bin $n)) -ceq (Get-Sha $source)) "the installed $n is not the one of the zip" }
        else { Assert-That (Test-Path -LiteralPath (Join-Path $bin $n)) "no installed $n" }
    }
    $task = Get-Task $mainTask
    Assert-That ($task -and "$($task.State)" -ne 'Disabled') "the task $mainTask is missing or disabled"
    Assert-That ("$($task.Actions[0].Arguments)" -match "--port $Port\b") "the task $mainTask starts the service with '$($task.Actions[0].Arguments)', not with port $Port"
    $wake = Get-Task $wakeTask
    if ($Expected -ceq $Version) { Assert-That ($wake -and "$($wake.State)" -eq 'Disabled') "the task $wakeTask is not registered, disabled until the service sets its time" }
    foreach ($left in $marker, (Join-Path $bin '.unverified'), (Join-Path $data 'bin.new'), (Join-Path $data 'bin.old')) { Assert-That (-not (Test-Path -LiteralPath $left)) "$left is left" }
    Write-Line "      $Expected answers on port $Port, its exes are those of the zip"
}

# The user's data: a config and a switch file written by hand, rows in the history of the running service.
function Write-UserConfig {
    $null = New-Item -ItemType Directory -Force -Path $data
    [IO.File]::WriteAllText((Join-Path $data 'config.json'), "{`n  // written by test-setup.ps1`n  `"capacityWh`": 777`n}`n")
    [IO.File]::WriteAllText((Join-Path $data 'no-hibernate'), '')
}
function Add-HistoryRow {
    $now = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    foreach ($i in 1..3) { $null = [BwSetupTest.Sqlite]::Number((Join-Path $data 'station.db'), "INSERT INTO reading(at, status, reason) VALUES ($($now - $i * 60), 2, 'setup-test')") }
    Assert-UserData
}
function Assert-UserData {
    Assert-That ([IO.File]::ReadAllText((Join-Path $data 'config.json')).Contains('// written by test-setup.ps1')) 'config.json was changed'
    # The service carries the switch file into its settings at the first start: what counts is that hibernation stays off.
    $modes = Get-Content -Raw -LiteralPath (Join-Path $data 'modes.json') | ConvertFrom-Json -AsHashtable
    Assert-That ($modes['autoHibernate'] -is [bool] -and -not $modes['autoHibernate']) "hibernation is no longer off: autoHibernate is '$($modes['autoHibernate'])'"
    $rows = [BwSetupTest.Sqlite]::Number((Join-Path $data 'station.db'), "SELECT COUNT(*) FROM reading WHERE reason = 'setup-test'")
    Assert-That ($rows -eq 3) "the history holds $rows of 3 rows"
    Write-Line '      the config, the switch file and the history are there'
}

function Install-Old {
    Write-UserConfig
    $code = Invoke-Program ([Environment]::ProcessPath) @('-NoProfile', '-NonInteractive', '-File', (Join-Path $oldPkg 'install.ps1'), '-Unattended', '-Port', "$customPort", '-Apply') -KeepPath
    # 2.2.0 does not know the built-in Administrator (the account of a GitHub runner) in an access list, removes its wake
    # task again and ends with 1; all else is installed, as the next line proves.
    $isBuiltIn = [Security.Principal.WindowsIdentity]::GetCurrent().User.IsWellKnown([Security.Principal.WellKnownSidType]::AccountAdministratorSid)
    Assert-That ($code -eq 0 -or ($code -eq 1 -and $isBuiltIn)) "install.ps1 of $oldVersion ended with exit code $code"
    Assert-Installed $oldVersion $oldPkg $customPort
    Add-HistoryRow
}

# Everything of the product off this machine. Reached only past the refusal above: nothing here was there before.
function Clear-Installation {
    if (-not $script:cleanMachine) { throw 'this machine was not found clean: nothing is removed' }
    foreach ($t in $tasks) {
        if (-not (Get-Task $t)) { continue }
        $null = Disable-ScheduledTask -TaskName $t
        Stop-ScheduledTask -TaskName $t
        Unregister-ScheduledTask -TaskName $t -Confirm:$false
    }
    Wait-Until "$data removed" {
        Get-Process | Where-Object { $_.Path -and $_.Path.StartsWith("$data\", [StringComparison]::OrdinalIgnoreCase) } | Stop-Process -Force -ErrorAction SilentlyContinue
        if (Test-Path -LiteralPath $data) { Remove-Item -LiteralPath $data -Recurse -Force -ErrorAction SilentlyContinue }
        -not (Test-Path -LiteralPath $data)
    } -LimitSec 60
    # The exe beside the uninstaller finds nothing to remove; then the entry goes.
    if (Get-AppsEntry) { Invoke-Uninstaller }
}
function Invoke-Uninstaller {
    $null = Invoke-Program ((Get-AppsEntry).UninstallString.Trim('"')) @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$(Join-Path $work 'uninstall.log')")
    # Inno's uninstaller works on in a copy of itself after its first process ended.
    Wait-Until 'no entry in Settings > Apps' { -not (Get-AppsEntry) }
}
function Assert-Removed {
    foreach ($t in $tasks) { Assert-That (-not (Get-Task $t)) "the task $t is left" }
    Assert-That (-not (Test-Path -LiteralPath $bin)) "$bin is left"
    Assert-That (-not (Get-Health $defaultPort)) 'the service still answers'
    foreach ($place in 'Desktop', 'Programs') {
        $link = Join-Path ([Environment]::GetFolderPath($place)) 'Bluetti Watcher.lnk'
        Assert-That (-not (Test-Path -LiteralPath $link)) "$link is left"
    }
}

# An open handle on the installed exe holds an install at the point where the task is disabled and nothing is moved yet
# (the install waits 30 s for it): the test acts there, whatever the speed of the machine.
function Start-HeldSetup {
    $script:handle = [IO.File]::Open((Join-Path $bin 'BluettiWatcher.exe'), [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
    $held = Start-Setup
    # The marker is written before the task is disabled: the marker alone is too early.
    Wait-Until 'Setup.exe has disabled the logon task' { $held.HasExited -or ((Test-Path -LiteralPath $marker) -and "$((Get-Task $mainTask).State)" -eq 'Disabled') } -PollMs 50
    Assert-That (-not $held.HasExited) 'Setup.exe ended although the installed exe was held open'
    $held
}
function Close-Handle { if ($script:handle) { $script:handle.Dispose(); $script:handle = $null } }
$script:handle = $null

# ---- what the cases need
$script:passed = 0
$script:failed = 0
$script:notRun = 0
# $Blocked = why the case cannot run here, '' = it can.
function Invoke-Case([string] $Name, [string] $Blocked, [scriptblock] $Body) {
    if ($Blocked) { $script:notRun++; Write-Line "not run: ${Name}: $Blocked"; return }
    Write-Line "----  $Name"
    $clock = [Diagnostics.Stopwatch]::StartNew()
    try {
        Clear-Installation
        & $Body
        $script:passed++
        Write-Line "ok    $Name ($([int]$clock.Elapsed.TotalSeconds) s)"
    }
    catch {
        $script:failed++
        Write-Line "FAIL  ${Name}: $($_.Exception.Message) (line $($_.InvocationInfo.ScriptLineNumber))"
        foreach ($t in $tasks) { $x = Get-Task $t; Write-Line "      task ${t}: $(if ($x) { $x.State } else { 'none' })" }
        foreach ($log in @(Join-Path $work "setup-$script:setups.log"; Join-Path $work 'uninstall.log'; Join-Path $data 'update.log'; Join-Path $data 'service.log')) {
            if (Test-Path -LiteralPath $log) { Write-Line "      == $log"; Get-Content -LiteralPath $log -Tail 30 | ForEach-Object { Write-Line "      $_" } }
        }
    }
    finally {
        Close-Handle
        # A failed case leaves no program at work for the next one.
        foreach ($p in $script:started) { if (-not $p.HasExited) { $p.Kill($true) } }
        $script:started.Clear()
    }
}

# The session a logon task of this user starts in; $null when it does not start.
function Get-TaskSession {
    $name = "BluettiWatcherTest-$([Guid]::NewGuid())"
    $answer = Join-Path $work 'session.txt'
    $action = New-ScheduledTaskAction -Execute ([Environment]::ProcessPath) -Argument "-NoProfile -NonInteractive -Command `"[IO.File]::WriteAllText('$answer', [Diagnostics.Process]::GetCurrentProcess().SessionId)`""
    $principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive -RunLevel Limited
    try {
        $null = Register-ScheduledTask -TaskName $name -Action $action -Principal $principal -Settings (New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries)
        Start-ScheduledTask -TaskName $name
        try { Wait-Until 'the task has answered' { (Test-Path -LiteralPath $answer) -and (Get-Item -LiteralPath $answer).Length } -LimitSec 60 } catch { return $null }
        [int][IO.File]::ReadAllText($answer)
    }
    finally { if (Get-Task $name) { Unregister-ScheduledTask -TaskName $name -Confirm:$false } }
}

# 2.2.0 as it was released, unpacked; '' or why it is not there.
function Expand-OldRelease {
    try {
        if (-not $OldZip) {
            $script:OldZip = Join-Path $work 'old.zip'
            Invoke-WebRequest -Uri $oldUrl -OutFile $script:OldZip -MaximumRetryCount 4 -RetryIntervalSec 5 -TimeoutSec 60
        }
        $have = Get-Sha $script:OldZip
        if ($have -ne $oldSha256) { return "the zip of $oldVersion has the hash $have, not $oldSha256" }
        Expand-Archive -LiteralPath $script:OldZip -DestinationPath $oldPkg
        ''
    }
    catch { "no zip of ${oldVersion}: $($_.Exception.Message)" }
}

$work = Join-Path ([IO.Path]::GetTempPath()) ('bluetti-watcher-setup-test-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
try {
    if ($args.Count) { Write-Output "test-setup: COULD NOT RUN: unknown argument $($args -join ' ')"; exit 2 }
    foreach ($name in 'Setup', 'Zip', 'Version') { if (-not (Get-Variable $name -ValueOnly)) { Write-Output "test-setup: COULD NOT RUN: -$name is not set"; exit 2 } }
    $Setup = (Resolve-Path -LiteralPath $Setup).ProviderPath
    $Zip = (Resolve-Path -LiteralPath $Zip).ProviderPath
    if ($OldZip) { $OldZip = (Resolve-Path -LiteralPath $OldZip).ProviderPath }
    $null = New-Item -ItemType Directory -Path $work
    $pkg = Join-Path $work 'pkg'
    $oldPkg = Join-Path $work 'old'
    Expand-Archive -LiteralPath $Zip -DestinationPath $pkg
    $exe = Join-Path $pkg 'bin\BluettiWatcher.exe'
    # Windows' own SQLite, as the service uses it.
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace BwSetupTest {
    public static class Sqlite {
        [DllImport("winsqlite3")] static extern int sqlite3_open16([MarshalAs(UnmanagedType.LPWStr)] string file, out IntPtr db);
        [DllImport("winsqlite3")] static extern int sqlite3_busy_timeout(IntPtr db, int ms);
        [DllImport("winsqlite3")] static extern int sqlite3_prepare16_v2(IntPtr db, [MarshalAs(UnmanagedType.LPWStr)] string sql, int bytes, out IntPtr statement, IntPtr tail);
        [DllImport("winsqlite3")] static extern int sqlite3_step(IntPtr statement);
        [DllImport("winsqlite3")] static extern long sqlite3_column_int64(IntPtr statement, int column);
        [DllImport("winsqlite3")] static extern int sqlite3_finalize(IntPtr statement);
        [DllImport("winsqlite3")] static extern int sqlite3_close(IntPtr db);
        /// <summary>The first number a statement answers; -1 when it answers no row.</summary>
        public static long Number(string file, string sql) {
            if (!System.IO.File.Exists(file)) throw new InvalidOperationException("no " + file);
            IntPtr db, statement = IntPtr.Zero;
            int code = sqlite3_open16(file, out db);
            try {
                if (code == 0) { sqlite3_busy_timeout(db, 30000); code = sqlite3_prepare16_v2(db, sql, -1, out statement, IntPtr.Zero); }
                if (code == 0) code = sqlite3_step(statement);
                if (code == 100) return sqlite3_column_int64(statement, 0);
                if (code == 101) return -1;
                throw new InvalidOperationException("SQLite error " + code + " of: " + sql);
            }
            finally { sqlite3_finalize(statement); sqlite3_close(db); }
        }
    }
}
'@

    $elevated = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    $taskSession = Get-TaskSession
    Write-Line "$([Environment]::OSVersion.VersionString), elevated: $elevated, this process in session $([Diagnostics.Process]::GetCurrentProcess().SessionId), an interactive logon task: $(if ($null -eq $taskSession) { 'does not start' } else { "session $taskSession" })"
    $noSession = if ($null -eq $taskSession) { 'an interactive logon task does not start here' } elseif ($taskSession -eq 0) { 'a logon task starts in session 0 here, which the service refuses' } else { '' }
    $noOld = if ($noSession) { $noSession } else { Expand-OldRelease }

    Invoke-Case 'no PowerShell on the PATH of what is started' '' {
        $code = Invoke-Program (Join-Path ([Environment]::SystemDirectory) 'where.exe') @('pwsh', 'powershell')
        Assert-That ($code -eq 1) 'where.exe finds one'
    }

    Invoke-Case 'clean: a silent Setup.exe' $noSession {
        Invoke-Setup
        Assert-Installed $Version $pkg $defaultPort
        $entry = Get-AppsEntry
        Assert-That ($entry -and $entry.DisplayVersion -ceq $Version) "Settings > Apps shows '$(if ($entry) { $entry.DisplayVersion })', not $Version"
    }

    Invoke-Case "upgrade: Setup.exe over $oldVersion" $noOld {
        Install-Old
        Invoke-Setup
        Assert-Installed $Version $pkg $customPort
        Assert-UserData
    }

    Invoke-Case "hand-over: $oldVersion starts tools\update-run.ps1 of the zip" $noOld {
        Install-Old
        $update = Join-Path $data 'update'
        $now = [DateTime]::UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", [cultureinfo]::InvariantCulture)
        $stateFile = Join-Path $data 'update-state.json'
        # The attempt first, as the service does: without it the running 2.2.0 takes the package for a leftover.
        [IO.File]::WriteAllText("$stateFile.test", "{`"auto`":false,`"attempt`":{`"from`":`"$oldVersion`",`"to`":`"$Version`",`"startedAt`":`"$now`"}}")
        [IO.File]::Move("$stateFile.test", $stateFile, $true)
        Expand-Archive -LiteralPath $Zip -DestinationPath (Join-Path $update "$Version\pkg")
        Copy-Item -LiteralPath $Zip -Destination (Join-Path $update $Version)
        [IO.File]::WriteAllText((Join-Path $update 'request.json'), "{`"version`":`"$Version`",`"from`":`"$oldVersion`",`"port`":$customPort,`"auto`":false,`"requestedAt`":`"$now`"}")
        $code = Invoke-Program ([Environment]::ProcessPath) @('-NoProfile', '-NonInteractive', '-File', (Join-Path $update "$Version\pkg\tools\update-run.ps1"), '-Register')
        Assert-That ($code -eq 0) "update-run.ps1 -Register ended with exit code $code"
        # The new service reads result.json, notes its outcome in its state and removes the file.
        $state = { try { Get-Content -Raw -LiteralPath $stateFile | ConvertFrom-Json -AsHashtable } catch { $null } }
        Wait-Until 'the update is over and the service has read its result' { $s = & $state; $s -and -not $s['attempt'] -and -not (Get-Task $updateTask) }
        $failure = (& $state)['failed']
        Assert-That (-not $failure) "the service notes a failed update: $($failure | ConvertTo-Json -Compress)"
        Assert-Installed $Version $pkg $customPort
        Assert-UserData
    }

    Invoke-Case 'cut: Setup.exe killed in the swap, then repaired' $noOld {
        Install-Old
        $cut = Start-HeldSetup
        $cut.Kill($true)
        $null = $cut.WaitForExit(30000)
        Close-Handle
        Assert-That ((Test-Path -LiteralPath $marker) -and "$((Get-Task $mainTask).State)" -eq 'Disabled') 'the kill left no cut installation: nothing to repair'
        Write-Line "      killed with the task $mainTask disabled"
        $code = Invoke-Program $exe @('--install', '--repair', '--port', "$customPort")
        Assert-That ($code -eq 0) "--install --repair ended with exit code $code"
        Wait-Until "$oldVersion answers again" { $h = Get-Health $customPort; $h -and $h.version -ceq "$oldVersion.0" }
        Assert-That ("$((Get-Task $mainTask).State)" -ne 'Disabled' -and -not (Test-Path -LiteralPath $marker)) 'the repair left the task disabled'
        Invoke-Setup
        Assert-Installed $Version $pkg $customPort
        Assert-UserData
    }

    Invoke-Case 'downgrade: a newer version stays' $noSession {
        $null = New-Item -ItemType Directory -Force -Path $bin
        # Nothing but its file version is read. pwsh compiles no exe; csc.exe of .NET Framework is part of Windows.
        $source = Join-Path $work 'newer.cs'
        [IO.File]::WriteAllText($source, '[assembly: System.Reflection.AssemblyFileVersion("99.0.0.0")] class P { static void Main() { } }')
        $installed = Join-Path $bin 'BluettiWatcher.exe'
        $code = Invoke-Program (Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') @('/nologo', "/out:$installed", $source)
        Assert-That ($code -eq 0) "csc.exe ended with exit code $code"
        $newer = Get-Sha $installed
        Assert-SetupRefused '\[downgrade\] .*99\.0\.0'
        $code = Invoke-Program $exe @('--install', '--unattended')
        Assert-That ($code -eq 5) "--install over a newer version ended with exit code $code, not 5"
        Assert-That ((Get-Sha $installed) -ceq $newer) 'the newer version was replaced'
    }

    Invoke-Case 'taken port: nothing is installed' $noSession {
        $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, $defaultPort)
        $listener.Start()
        try {
            # This process is the one that listens, and it is named.
            Assert-SetupRefused "\[port-taken\] .*$defaultPort.*$([regex]::Escape((Split-Path ([Environment]::ProcessPath) -Leaf)))"
            Assert-That (-not (Test-Path -LiteralPath $bin)) "$bin is there"
        }
        finally { $listener.Stop() }
        Invoke-Setup
        Assert-Installed $Version $pkg $defaultPort
    }

    Invoke-Case 'two at once' $noSession {
        Invoke-Setup
        Assert-Installed $Version $pkg $defaultPort
        $first = Start-HeldSetup
        $code = Invoke-Program $exe @('--install', '--unattended')
        Assert-That ($code -eq 2) "a second install while the first one works ended with exit code $code, not 2"
        Close-Handle
        $code = Wait-Program $first 'the first Setup.exe'
        Assert-That ($code -eq 0) "the first Setup.exe ended with exit code $code"
        Assert-Installed $Version $pkg $defaultPort
        # Together from the start: which one works is open, one at least must, and no half installation stays.
        $both = @((Start-Setup), (Start-Setup))
        $codes = @($both | ForEach-Object { Wait-Program $_ 'one of two Setup.exe' })
        Write-Line "      two Setup.exe: exit $($codes -join ' and ')"
        Assert-That ($codes -contains 0) "two Setup.exe together: exit $($codes -join ' and ')"
        Assert-Installed $Version $pkg $defaultPort
    }

    Invoke-Case 'uninstall: the data kept, then deleted' $noSession {
        Write-UserConfig
        Invoke-Setup
        Assert-Installed $Version $pkg $defaultPort
        Add-HistoryRow
        Invoke-Uninstaller
        Assert-Removed
        Assert-UserData
        Invoke-Setup
        Assert-Installed $Version $pkg $defaultPort
        Assert-UserData
        $code = Invoke-Program $exe @('--uninstall', '--delete-data')
        Assert-That ($code -eq 0) "--uninstall --delete-data ended with exit code $code"
        Assert-Removed
        Assert-That (-not (Test-Path -LiteralPath $data)) "$data is left"
        Invoke-Uninstaller
    }

    Clear-Installation
    Write-Output "test-setup: $script:passed passed, $script:failed failed, $script:notRun not run"
    exit $(if ($script:failed) { 1 } elseif ($script:notRun -or -not $script:passed) { 2 } else { 0 })
}
catch {
    Write-Output "test-setup: COULD NOT RUN: $($_.Exception.Message) at line $($_.InvocationInfo.ScriptLineNumber)"
    exit $(if ($script:failed) { 1 } else { 2 })
}
finally { if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue } }
