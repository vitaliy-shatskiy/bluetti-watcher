<#
test-install.ps1 - install.ps1 against temp data directories (LOCALAPPDATA pointed at a temp folder for the child only): the
switches its exe gets, the config.json it writes, a release told from a checkout; and tools/broker-task.ps1 on fakes. The exe
is a stand-in that prints its arguments: nothing is installed or registered. The installation itself is tested in
tests/BluettiWatcher.Tests/Install.

  pwsh -NoProfile -File tools/test-install.ps1

Exit: 0 every case passed · 1 a case failed · 2 did not run.
#>
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$installer = Join-Path $repo 'install.ps1'
if (-not (Test-Path -LiteralPath $installer)) { Write-Output "test-install: COULD NOT RUN: no $installer"; exit 2 }
try {
    $base = Join-Path ([IO.Path]::GetTempPath()) ('bluetti-watcher-install-test-' + [Guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $base
}
catch { Write-Output "test-install: COULD NOT RUN: $($_.Exception.Message)"; exit 2 }

$script:failed = 0
$script:passed = 0
$script:n = 0
function Check([string] $name, [bool] $ok, [string] $detail = '') {
    if ($ok) { $script:passed++ } else { $script:failed++; Write-Output "FAIL  $name $detail" }
}

# install.ps1 in a child pwsh whose LOCALAPPDATA is a fresh temp folder. Config: $null = none, else its text. Installed: the
# text of the installed exe. BW_FAKE_EXIT is what the release's stand-in exe answers.
function Invoke-Install([string] $Script = $installer, [string[]] $Extra = @(), $Config = $null, $Installed = $null, [int] $Exit = 0) {
    $script:n++
    $local = Join-Path $base "local$script:n"
    $data = Join-Path $local 'bluetti-watcher'
    $null = New-Item -ItemType Directory -Path $local
    if ($null -ne $Config) { $null = New-Item -ItemType Directory -Path $data; [IO.File]::WriteAllText((Join-Path $data 'config.json'), $Config) }
    if ($null -ne $Installed) { $null = New-Item -ItemType Directory -Path (Join-Path $data 'bin'); [IO.File]::WriteAllText((Join-Path $data 'bin\BluettiWatcher.exe'), $Installed) }
    $list = { @(Get-ChildItem -LiteralPath $local -Recurse -Force | Where-Object FullName -Like "$data*" | ForEach-Object FullName) -join '|' }
    $before = & $list
    $saved = $env:LOCALAPPDATA
    try {
        $env:LOCALAPPDATA = $local
        $env:BW_FAKE_EXIT = "$Exit"
        $out = @(& pwsh -NoProfile -NonInteractive -File $Script @Extra 2>&1 | ForEach-Object { "$_" })
        $code = $LASTEXITCODE
    }
    finally { $env:LOCALAPPDATA = $saved; $env:BW_FAKE_EXIT = $null }
    $file = Join-Path $data 'config.json'
    @{ Text = ($out -join "`n"); Code = $code; Unchanged = ($before -ceq (& $list)); Config = $(if (Test-Path -LiteralPath $file) { [IO.File]::ReadAllText($file) })
        Passed = "$($out | Where-Object { $_ -clike 'exe: *' })" }
}

try {
    # ---- a release: the exe does the work and gets the switches. The stand-in is compiled by Windows PowerShell (pwsh
    # writes no exe); it prints its arguments and whether config.json was there, and ends with BW_FAKE_EXIT.
    $rel = Join-Path $base 'release'
    foreach ($d in 'bin', 'tools') { $null = New-Item -ItemType Directory -Path (Join-Path $rel $d) }
    Copy-Item -LiteralPath $installer -Destination $rel
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'broker-task.ps1') -Destination (Join-Path $rel 'tools')
    $relExe = Join-Path $rel 'bin\BluettiWatcher.exe'
    $compile = Join-Path $base 'compile.ps1'
    [IO.File]::WriteAllText($compile, @"
param(`$Out)
`$ErrorActionPreference = 'Stop'
Add-Type -OutputType ConsoleApplication -OutputAssembly `$Out -TypeDefinition 'class P { static int Main(string[] a) {
  System.Console.WriteLine("exe: " + string.Join(" ", a));
  return int.Parse(System.Environment.GetEnvironmentVariable("BW_FAKE_EXIT")); } }'
"@)
    $said = & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File $compile -Out $relExe 2>&1
    if ($LASTEXITCODE) { throw "the stand-in exe was not compiled: $said" }
    $release = Join-Path $rel 'install.ps1'
    # -Apply as the service never reaches the broker step, so it is safe in an elevated shell too: nothing but the stand-in runs.
    foreach ($c in @(
            @{ Line = @(); Exe = '--install --dry-run' }
            @{ Line = @('-Port', '18999'); Exe = '--install --port 18999 --dry-run' }
            @{ Line = @('-Unattended'); Exe = '--install --unattended --dry-run' }
            @{ Line = @('-Repair'); Exe = '--install --repair --dry-run' }
            @{ Line = @('-Unattended', '-Port', '18999', '-Apply'); Exe = '--install --unattended --port 18999' }
            @{ Line = @('-Repair', '-Apply'); Exe = '--install --repair' }
            @{ Line = @('-RemoveWake', '-Apply'); Exe = '--uninstall --wake-only' }
        )) {
        $r = Invoke-Install -Script $release -Extra $c.Line
        Check "release, '$($c.Line -join ' ')': the exe gets '$($c.Exe)'" ($r.Code -eq 0 -and $r.Passed -ceq "exe: $($c.Exe)") $r.Text
        Check "release, '$($c.Line -join ' ')': nothing written by the script" $r.Unchanged $r.Text
    }
    foreach ($exit in 1, 2, 3, 4, 5) {
        $r = Invoke-Install -Script $release -Extra '-Unattended', '-Apply' -Exit $exit
        Check "release: the exe's exit code $exit is the script's" ($r.Code -eq $exit) "exit $($r.Code)"
    }
    $r = Invoke-Install -Script $release
    Check 'release, dry run: the broker steps are the elevated part' ($r.Text -match '(?m)^elevated part \(the admin broker' -and $r.Text -match "would\s+elevated: register the task 'BluettiWatcherBroker': SYSTEM" -and $r.Text -match 'install\.ps1 -Broker -Apply in an elevated shell') $r.Text
    $r = Invoke-Install -Script $release -Extra '-Unattended'
    Check 'release, unattended: no admin broker, not even named' ($r.Text -notmatch '(?i)elevated|broker') $r.Text

    # ---- -Mac and -CapacityWh: a new config.json only
    $r = Invoke-Install -Script $release -Extra '-Mac', 'AA:BB:CC:DD:EE:01', '-CapacityWh', '2048'
    Check '-Mac, dry run: named, not written' ($r.Code -eq 0 -and $r.Unchanged -and $r.Text -match 'would\s+write .+config\.json with mac AA:BB:CC:DD:EE:01 and capacityWh 2048') $r.Text
    foreach ($c in @(
            @{ Line = @('-Mac', 'AA:BB:CC:DD:EE:01', '-CapacityWh', '2048'); Want = '{"mac":"AA:BB:CC:DD:EE:01","capacityWh":2048}' }
            @{ Line = @('-Mac', 'AA:BB:CC:DD:EE:01'); Want = '{"mac":"AA:BB:CC:DD:EE:01"}' }
            @{ Line = @('-CapacityWh', '2048'); Want = '{"capacityWh":2048}' }
        )) {
        $r = Invoke-Install -Script $release -Extra ($c.Line + '-Unattended', '-Apply')
        Check "new config ($($c.Line -join ' ')): only the keys given" ($r.Code -eq 0 -and ($r.Config | ConvertFrom-Json | ConvertTo-Json -Compress) -ceq $c.Want -and $r.Config -notmatch ',\s*\}') "$($r.Text) $($r.Config)"
    }
    foreach ($exit in 2, 5) {
        $r = Invoke-Install -Script $release -Extra '-Mac', 'AA:BB:CC:DD:EE:01', '-Unattended', '-Apply' -Exit $exit
        Check "exit ${exit}, nothing installed: the new config.json goes again" ($r.Code -eq $exit -and $null -eq $r.Config) "$($r.Text) $($r.Config)"
    }
    $r = Invoke-Install -Script $release -Extra '-Mac', 'AA:BB:CC:DD:EE:01', '-Unattended', '-Apply' -Exit 1
    Check 'exit 1: the config.json stays, a later run keeps it' ($r.Config -match 'AA:BB:CC:DD:EE:01') $r.Text
    $kept = '{ "mac": "AA:BB:CC:DD:EE:09" }'
    foreach ($exit in 0, 2) {
        $r = Invoke-Install -Script $release -Config $kept -Extra '-Mac', 'AA:BB:CC:DD:EE:0A', '-CapacityWh', '2048', '-Unattended', '-Apply' -Exit $exit
        Check "an existing config.json is never changed (exit $exit), and that is said" ($r.Config -ceq $kept -and $r.Text -match 'config\.json stays as it is \(-Mac and -CapacityWh are for a new one only') "$($r.Text) $($r.Config)"
    }
    foreach ($c in @(
            @{ Line = @('-Mac', 'not-a-mac'); Says = '-Mac is not a Bluetooth address: not-a-mac' }
            @{ Line = @('-CapacityWh', '0'); Says = '-CapacityWh must be a positive number of Wh: 0' }
            @{ Line = @('-CapacityWh', '-5'); Says = '-CapacityWh must be a positive number of Wh: -5' }
        )) {
        $r = Invoke-Install -Script $release -Extra $c.Line
        Check "$($c.Line -join ' '), dry run: blocked, exit 1" ($r.Code -eq 1 -and $r.Text.Contains("blocked: $($c.Says)")) $r.Text
        $r = Invoke-Install -Script $release -Extra ($c.Line + '-Unattended', '-Apply')
        Check "$($c.Line -join ' '), -Apply: exit 2, the exe never runs" ($r.Code -eq 2 -and -not $r.Passed -and $r.Unchanged) $r.Text
    }

    # ---- a checkout: published first, then the same command
    $r = Invoke-Install
    Check 'checkout, dry run: would publish, runs nothing' ($r.Code -eq 0 -and $r.Text -match 'would\s+publish the exe \(NativeAOT\) into a temp folder and run its --install' -and $r.Unchanged) $r.Text
    $r = Invoke-Install -Extra '-Fallback'
    Check 'checkout: -Fallback is the single file' ($r.Text -match 'would\s+publish the exe \(trimmed self-contained single file\)') $r.Text
    # The publish is a stand-in that leaves the release's exe where -Out says.
    $src = Join-Path $base 'checkout'
    foreach ($d in 'tools', 'power-mode', 'src\BluettiWatcher') { $null = New-Item -ItemType Directory -Path (Join-Path $src $d) }
    Copy-Item -LiteralPath $installer -Destination $src
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'broker-task.ps1') -Destination (Join-Path $src 'tools')
    [IO.File]::WriteAllText((Join-Path $src 'src\BluettiWatcher\BluettiWatcher.csproj'), '<Project />')
    [IO.File]::WriteAllText((Join-Path $src 'power-mode\power-mode.ps1'), '# stand-in')
    $publish = Join-Path $src 'tools\publish.ps1'
    [IO.File]::WriteAllText($publish, "param([string] `$Out, [switch] `$Fallback) `$null = New-Item -ItemType Directory -Path `$Out; Copy-Item '$relExe' `$Out; `"published to `$Out`$(if (`$Fallback) { ' fallback' })`"; exit 0")
    $r = Invoke-Install -Script (Join-Path $src 'install.ps1') -Extra '-Unattended', '-Apply', '-Fallback'
    $out = [regex]::Match($r.Text, 'published to (.+) fallback').Groups[1].Value
    Check 'checkout, -Apply: publishes, then the same command' ($r.Code -eq 0 -and $r.Passed -ceq 'exe: --install --unattended' -and $out) $r.Text
    Check 'checkout, -Apply: the temp folder is gone' ($out -and -not (Test-Path -LiteralPath (Split-Path $out))) $out
    [IO.File]::WriteAllText($publish, 'param([string] $Out) exit 1')
    $r = Invoke-Install -Script (Join-Path $src 'install.ps1') -Extra '-Mac', 'AA:BB:CC:DD:EE:01', '-Unattended', '-Apply'
    Check 'checkout: a failed publish is exit 1, nothing written' ($r.Code -eq 1 -and -not $r.Passed -and $r.Unchanged) $r.Text

    # ---- -RemoveWake
    $r = Invoke-Install -Script $release -Extra '-RemoveWake'
    Check 'remove wake, dry run: named, the exe not run' ($r.Code -eq 0 -and $r.Text -match 'would\s+remove the wake task' -and -not $r.Passed) $r.Text
    $r = Invoke-Install -Extra '-RemoveWake'
    Check 'remove wake, a checkout with nothing installed: blocked' ($r.Code -eq 1 -and $r.Text -match 'blocked: there is no .+bluetti-watcher\\bin\\BluettiWatcher\.exe') $r.Text

    # ---- -Broker without -Apply: the broker's steps alone; no installed exe = blocked, exit 1, nothing written
    $r = Invoke-Install -Extra '-Broker'
    Check 'broker: folder step' ($r.Text -match 'would\s+create .+\\BluettiWatcher\\broker with profiles\\.+ and .+\\BluettiWatcherBroker with requests\\') $r.Text
    Check 'broker: exe copy step, never the user bin' ($r.Text -match 'would\s+copy .+BluettiWatcher\.exe to .+\\broker\\bin\\BluettiWatcher\.exe \(SYSTEM runs this copy') $r.Text
    Check 'broker: task step' ($r.Text -match "would\s+register the task 'BluettiWatcherBroker': SYSTEM, no trigger") $r.Text
    Check 'broker: no exe blocks, exit 1' ($r.Code -eq 1 -and $r.Text -match 'blocked: no installed .+BluettiWatcher\.exe to copy') "exit $($r.Code)"
    Check 'broker: nothing written' $r.Unchanged
    Check 'broker: from a checkout refused (nothing to verify the installed exe against)' ($r.Text -match 'blocked: from a source checkout the installed .+ cannot be verified') $r.Text
    # from a release: the installed exe must be the release's exe (its SHA-256), else blocked
    $r = Invoke-Install -Script $release -Extra '-Broker' -Installed 'trojan'
    Check 'broker, release: an installed exe that differs is blocked' ($r.Code -eq 1 -and $r.Text -match 'blocked: the installed .+ is not this release''s exe') $r.Text
    [IO.File]::WriteAllText($relExe, 'stand-in')
    $r = Invoke-Install -Script $release -Extra '-Broker' -Installed 'stand-in'
    Check 'broker, release: the installed exe is the release''s, not blocked' ($r.Code -eq 0 -and $r.Text -notmatch 'blocked:' -and -not $r.Passed) $r.Text
    # Install-WatcherBroker against fake icacls / Task Scheduler in a temp folder: what SYSTEM runs, who may write.
    & {
        . (Join-Path $PSScriptRoot 'broker-task.ps1')
        $root = Join-Path $base 'broker'
        $exchange = Join-Path $base 'exchange'
        $goodAcl = { param($path) @{ owner = 'S-1-5-32-544'; protected = $true; aces = @() } }
        $src = Join-Path $base 'src-bin\BluettiWatcher.exe'
        $null = New-Item -ItemType Directory -Force -Path (Split-Path $src)
        [IO.File]::WriteAllText($src, 'exe')
        $srcSha = (Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash
        $sid = 'S-1-5-21-1-2-3-1001'
        $calls = [Collections.Generic.List[string]]::new()
        $registered = @{}
        $ops = @{
            Icacls   = { param([string[]] $list) $calls.Add($list -join ' ') }.GetNewClosure()
            Register = { param($name, $xml, $sddl) $registered.name = $name; $registered.xml = $xml; $registered.sddl = $sddl }.GetNewClosure()
            Query    = { param($name) $registered.xml }.GetNewClosure()
            ReadAcl  = $goodAcl
        }
        $r = Install-WatcherBroker -Root $root -Exchange $exchange -SourceExe $src -Sha256 $srcSha -Sid $sid -Ops $ops
        Check 'broker: installed' $r.ok $r.text
        Check 'broker: the exe is copied into the admin folder' ((Get-Content -Raw (Join-Path $root 'bin\BluettiWatcher.exe')) -eq 'exe')
        Check 'broker: the task runs that copy as SYSTEM with --broker' ($registered.xml -match '<UserId>S-1-5-18</UserId>' -and $registered.xml.Contains("<Command>$root\bin\BluettiWatcher.exe</Command>") -and $registered.xml -match '<Arguments>--broker</Arguments>') $registered.xml
        Check 'broker: the task has no trigger' ($registered.xml -notmatch '<Triggers>') $registered.xml
        Check 'broker: the user may read and run the task only' ($registered.sddl -ceq "D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;FRFX;;;$sid)") $registered.sddl
        Check 'broker: inheritance cut, the user reads' (@($calls | Where-Object { $_.StartsWith("$root /inheritance:r") -and $_.Contains("*${sid}:(OI)(CI)RX") -and $_ -notmatch "\*${sid}:\(OI\)\(CI\)(F|M|W)" }).Count -eq 1) ($calls -join ' | ')
        Check 'broker: requests lets the user add files, never folders' (@($calls | Where-Object { $_ -match 'requests' -and $_.Contains("*${sid}:(WD)") -and $_ -notmatch '\(AD\)|\(CI\)' }).Count -eq 1) ($calls -join ' | ')
        Check 'broker: owner Administrators after every file is written' ($calls[$calls.Count - 1] -match '/setowner \*S-1-5-32-544 /T') ($calls -join ' | ')
        $policy = Get-Content -Raw (Join-Path $root 'policy.json') | ConvertFrom-Json
        Check 'broker: the policy names the user and allows nothing' ($policy.userSid -eq $sid -and @($policy.services).Count -eq 0 -and @($policy.tasks).Count -eq 0 -and @($policy.profiles).Count -eq 0) (Get-Content -Raw (Join-Path $root 'policy.json'))
        [IO.File]::WriteAllText((Join-Path $root 'policy.json'), '{"keep":1}')
        $null = Install-WatcherBroker -Root $root -Exchange $exchange -SourceExe $src -Sha256 $srcSha -Sid $sid -Ops $ops
        Check 'broker: an existing policy is never replaced' ((Get-Content -Raw (Join-Path $root 'policy.json')) -eq '{"keep":1}')
        $ops.Query = { param($name) '<Task><Principals><Principal><UserId>S-1-5-21-9</UserId></Principal></Principals></Task>' }
        $r = Install-WatcherBroker -Root $root -Exchange $exchange -SourceExe $src -Sha256 $srcSha -Sid $sid -Ops $ops
        Check 'broker: a task read back as another account fails' (-not $r.ok -and $r.text -match 'not registered as written') $r.text

        # BW-1: the user's bin exe changed after the elevated run took its SHA-256: refused, the copy SYSTEM runs untouched
        $ops.Query = { param($name) $registered.xml }.GetNewClosure()
        $registered.Clear()
        [IO.File]::WriteAllText($src, 'trojan')
        $r = Install-WatcherBroker -Root $root -Exchange $exchange -SourceExe $src -Sha256 $srcSha -Sid $sid -Ops $ops
        Check 'broker: a source whose SHA-256 differs is refused' (-not $r.ok -and $r.text -match 'refused: .+SHA-256') $r.text
        Check 'broker: a refused source never replaces the copy SYSTEM runs' ((Get-Content -Raw (Join-Path $root 'bin\BluettiWatcher.exe')) -eq 'exe' -and -not (Test-Path -LiteralPath (Join-Path $root 'bin\BluettiWatcher.exe.new')))
        Check 'broker: a refused source registers nothing' ($registered.Count -eq 0)
        $r = Install-WatcherBroker -Root $root -Exchange $exchange -SourceExe $src -Sha256 '' -Sid $sid -Ops $ops
        Check 'broker: no verified SHA-256 is refused' (-not $r.ok -and $r.text -match 'refused: no verified SHA-256' -and $registered.Count -eq 0) $r.text
        $r = Install-WatcherBroker -Root $root -Exchange $exchange -SourceExe (Join-Path $base 'no-such.exe') -Sha256 $srcSha -Sid $sid -Ops $ops
        Check 'broker: a source that cannot be read is refused' (-not $r.ok -and $registered.Count -eq 0) $r.text
        # the installed copy changed after its check (here: during the last icacls): the read-back refuses, nothing registered
        [IO.File]::WriteAllText($src, 'exe')
        $installed = Join-Path $root 'bin\BluettiWatcher.exe'
        $ops.Icacls = { param([string[]] $list) if ($list[0] -ceq $exchange -and $list[1] -ceq '/setowner') { [IO.File]::WriteAllText($installed, 'swapped') } }.GetNewClosure()
        $r = Install-WatcherBroker -Root $root -Exchange $exchange -SourceExe $src -Sha256 $srcSha -Sid $sid -Ops $ops
        Check 'broker: an installed copy that differs from the verified one fails the read-back' (-not $r.ok -and $r.text -match 'read back: .+SHA-256' -and $registered.Count -eq 0) $r.text
    }

    # The broker's two folders and their ancestors, against fake icacls / ACL reads / Task Scheduler: what SYSTEM runs sits
    # in an admin-only tree no ancestor of which the user can rename, re-own or re-permission.
    & {
        . (Join-Path $PSScriptRoot 'broker-task.ps1')
        $sid = 'S-1-5-21-1-2-3-1001'
        $src = Join-Path $base 'src-bin2\BluettiWatcher.exe'
        $null = New-Item -ItemType Directory -Force -Path (Split-Path $src)
        [IO.File]::WriteAllText($src, 'exe')
        $srcSha = (Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash
        $world = {
            param([string] $name)
            $w = Join-Path $base $name
            @{ Root = Join-Path $w 'pf\BluettiWatcher\broker'; Exchange = Join-Path $w 'pd\BluettiWatcherBroker'; Old = Join-Path $w 'pd\BluettiWatcher\broker' }
        }
        # Every path reads as admin-owned, protected, the user reading only, unless $acls says otherwise.
        $read = 0x1200A9
        $acl = { param([string] $owner, [int] $userRights, [bool] $inheritOnly = $false) @{ owner = $owner; protected = $true; aces = @(
            @{ sid = 'S-1-5-32-544'; rights = 0x1F01FF; allow = $true; inheritOnly = $false }
            @{ sid = $sid; rights = $userRights; allow = $true; inheritOnly = $inheritOnly }) } }
        $newOps = {
            param([hashtable] $acls)
            $calls = [Collections.Generic.List[string]]::new()
            $reg = @{}
            $removed = [Collections.Generic.List[string]]::new()
            $acl = $acl; $sid = $sid; $read = $read
            @{
                Calls    = $calls
                Removed  = $removed
                Icacls   = { param([string[]] $list) $calls.Add($list -join ' ') }.GetNewClosure()
                Register = { param($name, $xml, $sddl) $reg[$name] = $xml }.GetNewClosure()
                Query    = { param($name) $reg[$name] }.GetNewClosure()
                ReadAcl  = { param([string] $path) if ($acls.ContainsKey($path)) { $a = $acls[$path]; if ($a -is [scriptblock]) { & $a } else { $a } } else { & $acl 'S-1-5-32-544' $read } }.GetNewClosure()
                RemoveTree = { param([string] $path) $removed.Add($path); [IO.Directory]::Delete($path, $true) }.GetNewClosure()
            }
        }
        $install = { param($w, $ops) Install-WatcherBroker -Root $w.Root -Exchange $w.Exchange -OldRoot $w.Old -SourceExe $src -Sha256 $srcSha -Sid $sid -Ops $ops }

        # a clean install: the exe and the policy under the admin root, requests and responses under the exchange root
        $w = & $world 'c1-clean'
        $ops = & $newOps @{}
        $r = & $install $w $ops
        Check 'c1: installed' $r.ok $r.text
        Check 'c1: the exe SYSTEM runs is under the admin root' ((Get-Content -Raw (Join-Path $w.Root 'bin\BluettiWatcher.exe')) -eq 'exe')
        Check 'c1: the policy is under the admin root' (Test-Path -LiteralPath (Join-Path $w.Root 'policy.json'))
        Check 'c1: requests and responses are under the exchange root only' ((Test-Path -LiteralPath (Join-Path $w.Exchange 'requests')) -and (Test-Path -LiteralPath (Join-Path $w.Exchange 'responses')) -and -not (Test-Path -LiteralPath (Join-Path $w.Root 'requests')))
        $calls = @($ops.Calls)
        Check 'c1: the admin root gives the user read only' (@($calls | Where-Object { $_.StartsWith("$($w.Root) /inheritance:r") -and $_.Contains("*${sid}:(OI)(CI)RX") -and $_ -notmatch "\*${sid}:\(OI\)\(CI\)(F|M|W)" }).Count -eq 1) ($calls -join ' | ')
        Check 'c1: the exchange root gives the user read only' (@($calls | Where-Object { $_.StartsWith("$($w.Exchange) /inheritance:r") -and $_.Contains("*${sid}:(OI)(CI)RX") }).Count -eq 1) ($calls -join ' | ')
        Check 'c1: requests lets the user add files' (@($calls | Where-Object { $_.StartsWith((Join-Path $w.Exchange 'requests')) -and $_.Contains("*${sid}:(WD)") -and $_ -notmatch '\(AD\)|\(CI\)' }).Count -eq 1) ($calls -join ' | ')
        Check 'c1: every child is reset to inherit, under both roots' (((@($calls | Where-Object { $_ -match '/reset /T' }) | ForEach-Object { ($_ -split ' /reset')[0] } | Sort-Object) -join ',') -ceq ((@('bin', 'exports', 'profiles' | ForEach-Object { Join-Path $w.Root $_ }) + @('requests', 'responses' | ForEach-Object { Join-Path $w.Exchange $_ }) | Sort-Object) -join ',')) ($calls -join ' | ')
        Check 'c1: the root ACL is set before its children are reset' ([Array]::FindIndex([string[]]$calls, [Predicate[string]]{ param($c) $c -match '/inheritance:r' }) -lt [Array]::FindIndex([string[]]$calls, [Predicate[string]]{ param($c) $c -match '/reset /T' })) ($calls -join ' | ')

        # an ancestor the user may delete, re-permission, re-own or add into: refused before anything changes
        $cases = @(
            @{ name = 'DELETE on the parent of the admin root'; path = { param($w) Split-Path $w.Root }; acl = (& $acl 'S-1-5-32-544' 0x10000) }
            @{ name = 'WRITE_DAC on the parent of the admin root'; path = { param($w) Split-Path $w.Root }; acl = (& $acl 'S-1-5-32-544' 0x40000) }
            @{ name = 'owner of an ancestor of the admin root'; path = { param($w) Split-Path (Split-Path $w.Root) }; acl = (& $acl $sid $read) }
            @{ name = 'add-subfolder on the parent of the exchange root'; path = { param($w) Split-Path $w.Exchange }; acl = (& $acl 'S-1-5-32-544' 0x4) }
            @{ name = 'delete-child on the parent of the exchange root'; path = { param($w) Split-Path $w.Exchange }; acl = (& $acl 'S-1-5-32-544' 0x40) }
            @{ name = 'an ACL that cannot be read'; path = { param($w) Split-Path $w.Root }; acl = { throw 'access denied' } }
        )
        $i = 0
        foreach ($c in $cases) {
            $w = & $world "c1-anc-$i"; $i++
            $null = New-Item -ItemType Directory -Force -Path (Split-Path $w.Root), (Split-Path $w.Exchange)
            $ops = & $newOps @{ (& $c.path $w) = $c.acl }
            $r = & $install $w $ops
            Check "c1: refused, $($c.name)" (-not $r.ok -and $r.text -match 'refused') $r.text
            Check "c1: nothing changed, $($c.name)" ($ops.Calls.Count -eq 0 -and -not (Test-Path -LiteralPath (Join-Path $w.Root 'bin'))) ($ops.Calls -join ' | ')
        }
        # inherit-only ACEs do not apply to the ancestor itself
        $w = & $world 'c1-io'
        $null = New-Item -ItemType Directory -Force -Path (Split-Path $w.Root)
        $r = & $install $w (& $newOps @{ (Split-Path $w.Root) = (& $acl 'S-1-5-32-544' 0x1F01FF $true) })
        Check 'c1: an inherit-only ACE on an ancestor is not a grant on it' $r.ok $r.text

        # the ACLs are read back after they are set (a root still writable by the user fails the install)
        $w = & $world 'c1-back'
        $r = & $install $w (& $newOps @{ $w.Root = (& $acl 'S-1-5-32-544' 0x1301BF) })
        Check 'c1: a root the user may still write fails the read-back' (-not $r.ok -and $r.text -match 'read back') $r.text
        $w = & $world 'c1-back2'
        $r = & $install $w (& $newOps @{ (Join-Path $w.Exchange 'responses') = (& $acl 'S-1-5-32-544' ($read -bor 0x2)) })
        Check 'c1: responses the user may add to fails the read-back' (-not $r.ok -and $r.text -match 'read back') $r.text
        $w = & $world 'c1-back3'
        $r = & $install $w (& $newOps @{ (Join-Path $w.Exchange 'requests') = (& $acl 'S-1-5-32-544' ($read -bor 0x2)) })
        Check 'c1: requests the user may add files to passes the read-back' $r.ok $r.text
        $w = & $world 'c1-back4'
        $r = & $install $w (& $newOps @{ (Join-Path $w.Root 'bin') = (& $acl $sid $read) })
        Check 'c1: a bin the user owns fails the read-back' (-not $r.ok -and $r.text -match 'read back') $r.text

        # upgrade: the old broker inside the flag folder is carried out and removed
        $w = & $world 'c1-upgrade'
        $null = New-Item -ItemType Directory -Force -Path (Join-Path $w.Old 'bin'), (Join-Path $w.Old 'profiles'), (Join-Path $w.Old 'requests')
        [IO.File]::WriteAllText((Join-Path $w.Old 'bin\BluettiWatcher.exe'), 'old')
        [IO.File]::WriteAllText((Join-Path $w.Old 'policy.json'), '{"version":1,"userSid":"S-1-5-21-1-2-3-1001","services":["WSearch"],"tasks":[],"profiles":["a.nip"],"profileInspector":""}')
        [IO.File]::WriteAllText((Join-Path $w.Old 'profiles\a.nip'), 'nip')
        $ops = & $newOps @{}
        $r = & $install $w $ops
        Check 'c1 upgrade: installed' $r.ok $r.text
        Check 'c1 upgrade: the old broker folder is gone' (-not (Test-Path -LiteralPath $w.Old) -and $ops.Removed -contains $w.Old) ($ops.Removed -join ',')
        Check 'c1 upgrade: the admin-owned policy is carried' ((Get-Content -Raw (Join-Path $w.Root 'policy.json')) -match 'WSearch') (Get-Content -Raw (Join-Path $w.Root 'policy.json'))
        Check 'c1 upgrade: the admin-owned profiles are carried' ((Get-Content -Raw (Join-Path $w.Root 'profiles\a.nip')) -eq 'nip')
        Check 'c1 upgrade: the carry is named' ($r.text -match 'carried') $r.text
        # a policy in the old folder the user owns is not carried (the user could write it): a fresh one, the old folder still removed
        $w = & $world 'c1-upgrade-user'
        $null = New-Item -ItemType Directory -Force -Path $w.Old
        [IO.File]::WriteAllText((Join-Path $w.Old 'policy.json'), '{"version":1,"userSid":"S-1-5-21-1-2-3-1001","services":["Evil"],"tasks":[],"profiles":[],"profileInspector":""}')
        $ops = & $newOps @{ (Join-Path $w.Old 'policy.json') = (& $acl $sid $read) }
        $r = & $install $w $ops
        Check 'c1 upgrade: a user-owned old policy is not carried' ($r.ok -and (Get-Content -Raw (Join-Path $w.Root 'policy.json')) -notmatch 'Evil' -and -not (Test-Path -LiteralPath $w.Old)) $r.text

        # the policy's user is the service task's principal, not the elevated caller
        $q = @{ Query = { param($name) if ($name -ceq 'BluettiWatcher') { '<Task><Principals><Principal id="Author"><UserId>S-1-5-21-7-7-7-1002</UserId><LogonType>InteractiveToken</LogonType></Principal></Principals></Task>' } else { $null } } }
        Check 'w1: the service task principal SID' ((Get-WatcherServiceUserSid -TaskName 'BluettiWatcher' -Ops $q) -ceq 'S-1-5-21-7-7-7-1002')
        Check 'w1: no service task, no SID' ($null -eq (Get-WatcherServiceUserSid -TaskName 'Missing' -Ops $q))
        $q2 = @{ Query = { param($name) '<Task><Principals><Principal id="Author"><UserId>NT AUTHORITY\SYSTEM</UserId></Principal></Principals></Task>' } }
        Check 'w1: a service task run as SYSTEM gives no user SID' ($null -eq (Get-WatcherServiceUserSid -TaskName 'BluettiWatcher' -Ops $q2))
        $r = Invoke-WatcherBrokerStep -Elevated $true -Root 'x' -Exchange 'y' -SourceExe $src -Sha256 $srcSha -Sid '' -Prefix 'MyEco' -Ops $q2
        Check 'w1: elevated with no service user: not installed, named' (-not $r.ok -and $r.text -match 'service task''s user cannot be read') $r.text

        # the old GPU cap tasks, below, against a broker in its own temp folders
        $root = Join-Path $base 'broker-gpu'
        $exchange = Join-Path $base 'exchange-gpu'
        $goodAcl = { param($path) @{ owner = 'S-1-5-32-544'; protected = $true; aces = @() } }

        # the old GPU cap tasks: their names from config powerMode.taskPrefix (key read case-sensitively, as the service does)
        $cfgDir = Join-Path $base 'prefix'
        $null = New-Item -ItemType Directory -Force -Path $cfgDir
        $cfgFile = Join-Path $cfgDir 'config.json'
        Check 'old gpu: no config = the default prefix' ((Get-WatcherPowerModeTaskPrefix $cfgFile) -ceq 'BluettiWatcherEco')
        [IO.File]::WriteAllText($cfgFile, "{`n  // a comment`n  `"mac`": `"AA:BB:CC:DD:EE:01`", `"powerMode`": { `"taskPrefix`": `"MyEco`" } }")
        Check 'old gpu: the prefix from the config' ((Get-WatcherPowerModeTaskPrefix $cfgFile) -ceq 'MyEco')
        [IO.File]::WriteAllText($cfgFile, '{ "powerMode": { "TaskPrefix": "MyEco" } }')
        Check 'old gpu: a key in the wrong case is not read' ((Get-WatcherPowerModeTaskPrefix $cfgFile) -ceq 'BluettiWatcherEco')
        foreach ($bad in '{ "powerMode": { "taskPrefix": "-Mutex" } }', '{ "mac": ') {
            [IO.File]::WriteAllText($cfgFile, $bad)
            Check "old gpu: no prefix from $bad" ($null -eq (Get-WatcherPowerModeTaskPrefix $cfgFile))
        }
        Check 'old gpu: the two task names' ((@(Get-WatcherOldGpuTaskNames 'MyEco') -join ',') -ceq 'MyEcoGpuCap,MyEcoGpuRestore')

        # given registered tasks and fakes for icacls / Task Scheduler; the GPU restore task is not there
        $present = @{ MyEcoGpuCap = '<Task>cap</Task>' }
        $deleted = [Collections.Generic.List[string]]::new()
        $newOps = {
            param([bool] $registerOk = $true, [bool] $deleteOk = $true)
            # locals, so each fake below closes over them
            $reg = @{}
            $present = $present
            $deleted = $deleted
            @{
                Icacls   = { param([string[]] $list) }
                ReadAcl  = $goodAcl
                Register = { param($name, $xml, $sddl) $reg[$name] = $xml }.GetNewClosure()
                Query    = { param($name) if ($reg.ContainsKey($name)) { if ($registerOk) { $reg[$name] } else { '<Task>other</Task>' } } elseif ($present.ContainsKey($name)) { $present[$name] } else { $null } }.GetNewClosure()
                Delete   = { param($name) if (-not $deleteOk) { throw 'ERROR: Access is denied.' }; $deleted.Add($name) }.GetNewClosure()
            }
        }
        $steps = @(Get-WatcherOldGpuTaskSteps -Prefix 'MyEco' -Ops (& $newOps))
        Check 'old gpu: dry run names each present task' ($steps.Count -eq 1 -and $steps[0] -match "remove the old GPU task 'MyEcoGpuCap'") ($steps -join ' | ')
        Check 'old gpu: dry run removes nothing' ($deleted.Count -eq 0)

        # when the broker registers, then the present old task goes and the missing one is not touched
        $deleted.Clear()
        $r = Complete-WatcherBroker -Root $root -Exchange $exchange -SourceExe $src -Sha256 $srcSha -Sid $sid -Prefix 'MyEco' -Ops (& $newOps)
        Check 'old gpu: removed after the broker registered' ($r.ok -and ($deleted -join ',') -ceq 'MyEcoGpuCap') "$($r.text) | $($deleted -join ',')"
        Check 'old gpu: the removal is named' ($r.text -match "removed the old GPU task 'MyEcoGpuCap'") $r.text
        # when the broker registration fails, then the old tasks stay (the only GPU cap path left)
        $deleted.Clear()
        $r = Complete-WatcherBroker -Root $root -Exchange $exchange -SourceExe $src -Sha256 $srcSha -Sid $sid -Prefix 'MyEco' -Ops (& $newOps $false)
        Check 'old gpu: kept when the broker was not registered' (-not $r.ok -and $deleted.Count -eq 0) "$($r.text) | $($deleted -join ',')"
        Check 'old gpu: kept is named' ($r.text -match 'old GPU tasks .*kept') $r.text
        # when the broker install throws, then the old tasks stay
        $deleted.Clear()
        $ops2 = & $newOps
        $ops2.Icacls = { param([string[]] $list) throw 'icacls failed' }
        $r = Complete-WatcherBroker -Root $root -Exchange $exchange -SourceExe $src -Sha256 $srcSha -Sid $sid -Prefix 'MyEco' -Ops $ops2
        Check 'old gpu: kept when the broker install threw' (-not $r.ok -and $deleted.Count -eq 0) $r.text
        # when the prefix is unknown, then nothing is removed and that is named
        $deleted.Clear()
        $r = Complete-WatcherBroker -Root $root -Exchange $exchange -SourceExe $src -Sha256 $srcSha -Sid $sid -Prefix $null -Ops (& $newOps)
        Check 'old gpu: no prefix, nothing removed' ($deleted.Count -eq 0 -and $r.text -match 'old GPU tasks') $r.text
        # when the removal fails, then it is named and the step fails
        $deleted.Clear()
        $r = Complete-WatcherBroker -Root $root -Exchange $exchange -SourceExe $src -Sha256 $srcSha -Sid $sid -Prefix 'MyEco' -Ops (& $newOps $true $false)
        Check 'old gpu: a failed removal fails the step, named' (-not $r.ok -and $r.text -match "could not remove the old GPU task 'MyEcoGpuCap'") $r.text

        # the normal install's broker step: not elevated = one line naming the elevated step, nothing registered, not a failure
        $deleted.Clear()
        $ops3 = & $newOps
        $r = Invoke-WatcherBrokerStep -Elevated $false -Root $root -Exchange $exchange -SourceExe $src -Sha256 $srcSha -Sid $sid -Prefix 'MyEco' -Ops $ops3
        Check 'not elevated: ok (the service install decides the exit)' ($r.ok) $r.text
        Check 'not elevated: names the elevated step' ($r.text -match 'run install\.ps1 -Broker -Apply in an elevated shell') $r.text
        Check 'not elevated: no broker yet, nothing about a stale copy' ($r.text -notmatch 'stale') $r.text
        Check 'not elevated: nothing registered or removed' ($null -eq (& $ops3.Query 'BluettiWatcherBroker') -and $deleted.Count -eq 0)
        # an upgrade with the broker registered: its copy of the exe is stale until the elevated step runs
        $ops3.Query = { param($name) if ($name -ceq 'BluettiWatcherBroker') { '<Task>broker</Task>' } else { $null } }
        $r = Invoke-WatcherBrokerStep -Elevated $false -Root $root -Exchange $exchange -SourceExe $src -Sha256 $srcSha -Sid $sid -Prefix 'MyEco' -Ops $ops3
        Check 'not elevated, broker registered: the copy is stale until the step runs' ($r.ok -and $r.text -match 'stale' -and $r.text -match 'install\.ps1 -Broker -Apply in an elevated shell') $r.text
        # elevated: the broker installed and the old GPU task removed
        $r = Invoke-WatcherBrokerStep -Elevated $true -Root $root -Exchange $exchange -SourceExe $src -Sha256 $srcSha -Sid $sid -Prefix 'MyEco' -Ops (& $newOps)
        Check 'elevated: the broker installed, the old GPU task removed' ($r.ok -and ($deleted -join ',') -ceq 'MyEcoGpuCap') "$($r.text) | $($deleted -join ',')"
    }
}
catch {
    Write-Output "FAIL  unexpected: $($_.Exception.Message) at $($_.InvocationInfo.ScriptLineNumber)"
    $script:failed++
}
finally {
    Remove-Item -LiteralPath $base -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Output "test-install: $script:passed passed, $script:failed failed"
if ($script:failed -gt 0) { exit 1 }
if ($script:passed -eq 0) { exit 2 }
exit 0
