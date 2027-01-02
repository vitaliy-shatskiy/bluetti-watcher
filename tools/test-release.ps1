<#
test-release.ps1 - tools/release.ps1 against throwaway git repositories in a temp folder (a bare one stands in for
origin) and a fake gh first on PATH: the checks (dirty tree, wrong branch, behind origin, no CHANGELOG section, an
existing tag, no usable key), -Push end to end (tag pushed, run watched, the hash and the attestation of the zip and of
Setup.exe, scripts, install dry run, update.json signed and uploaded) and -SignOnly; then what tools/package.ps1 refuses,
and the job of release.yml that publishes: it runs nothing of the repository, and only the files of the build pass.
The keys and the stand-in exes are made here. Offline; touches nothing outside its own temp directory, never the real
remote or GitHub.

  pwsh -NoProfile -File tools/test-release.ps1

Exit: 0 every case passed · 1 a case failed · 2 did not run.
#>
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$release = Join-Path $PSScriptRoot 'release.ps1'
if (-not (Test-Path -LiteralPath $release)) { Write-Output "test-release: COULD NOT RUN: no $release"; exit 2 }
if (-not (Get-Command git -ErrorAction SilentlyContinue)) { Write-Output 'test-release: COULD NOT RUN: git is not on PATH'; exit 2 }
try {
    . (Join-Path $PSScriptRoot 'update-sign.ps1')
    $base = Join-Path ([IO.Path]::GetTempPath()) ('bluetti-watcher-release-test-' + [Guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $base
    # The keys: Current and Spare of the test checkouts' UpdateKeys.cs, and one that is neither.
    $privates = [Collections.Generic.List[string]]::new()
    $publics = @(1..3 | ForEach-Object { New-UpdateKeyPair -Copy { param($text) $privates.Add($text) } })
    # The fake gh: verbs answered from BW_FAKE_GH_* variables the case sets. Each call goes to the log, with KEY when the
    # private key can be seen in its environment; the attestation is refused when what it must name differs.
    # BW_FAKE_GH_SETUP_SHA = the commit Setup.exe is attested from, empty = not attested.
    $fakeBin = Join-Path $base 'fake-bin'
    $null = New-Item -ItemType Directory -Path $fakeBin
    [IO.File]::WriteAllText((Join-Path $fakeBin 'gh.cmd'), "@pwsh -NoProfile -NonInteractive -File `"%~dp0gh.ps1`" %*`r`n")
    [IO.File]::WriteAllText((Join-Path $fakeBin 'gh.ps1'), @'
$verb = "$($args[0]) $($args[1])"
if ($verb -eq 'run list' -and $args -contains 'ci.yml') { $verb = 'run list ci' }
[IO.File]::AppendAllText($env:BW_FAKE_GH_LOG, "$verb$(if ($env:BLUETTI_UPDATE_KEY) { ' KEY' })`n")
switch ($verb) {
    'auth status' { if ($env:BW_FAKE_GH_AUTH -eq 'no') { 'You are not logged into any GitHub hosts.'; exit 1 }; 'Logged in'; exit 0 }
    # BW_FAKE_GH_CI: what each look at the CI of main finds, the last one from then on. Only the commit and branch asked for count.
    'run list ci' {
        $states = $env:BW_FAKE_GH_CI -split ','
        $looks = @([IO.File]::ReadAllLines($env:BW_FAKE_GH_LOG) -like 'run list ci*').Count
        $state = $states[[Math]::Min($looks, $states.Count) - 1]
        $said = $args -join ' '
        if ($state -eq 'error') { 'HTTP 502'; exit 1 }
        if ($state -eq 'none' -or $said -notlike "*--commit $env:BW_FAKE_GH_SHA*" -or $said -notlike '*--branch main*') { '[]'; exit 0 }
        $newest = if ($state -eq 'running') { '"status":"in_progress","conclusion":""' } else { "`"status`":`"completed`",`"conclusion`":`"$($state -replace '^after-failure-')`"" }
        $older = if ($state -like 'after-failure-*') { '{"databaseId":6,"status":"completed","conclusion":"failure"},' }
        "[$older{`"databaseId`":7,$newest}]"; exit 0
    }
    'run list' { "[{`"databaseId`":42,`"headSha`":`"$env:BW_FAKE_GH_SHA`"}]"; exit 0 }
    'run watch' { "run $($args[2]) watched"; exit [int]$env:BW_FAKE_GH_WATCH }
    'release download' {
        $dir = $args[[array]::IndexOf($args, '--dir') + 1]
        Get-ChildItem -LiteralPath $env:BW_FAKE_GH_ASSETS -File | Copy-Item -Destination $dir
        exit 0
    }
    'attestation verify' {
        $said = $args[3..($args.Count - 1)] -join ' '
        $want = "--repo vitaliy-shatskiy/bluetti-watcher --signer-workflow vitaliy-shatskiy/bluetti-watcher/.github/workflows/release.yml --source-digest $(if ($args[2] -like '*-setup.exe') { $env:BW_FAKE_GH_SETUP_SHA } else { $env:BW_FAKE_GH_SHA }) --source-ref refs/tags/v9.8.7 --deny-self-hosted-runners"
        if ($env:BW_FAKE_GH_ATTEST -eq 'no' -or $said -cne $want) { "Error: HTTP 404: Not Found ($said)"; exit 1 }
        exit 0
    }
    'release upload' {
        if ($env:BW_FAKE_GH_UPLOAD -eq 'no') { 'HTTP 502'; exit 1 }
        Copy-Item -LiteralPath $args[3] -Destination $env:BW_FAKE_GH_ASSETS
        exit 0
    }
}
"fake gh: unknown call $args"; exit 3
'@)
    # The stand-in exes, compiled by Windows PowerShell (pwsh writes no exe, and no file version): exe-<version>.exe answers
    # --install --dry-run with BW_FAKE_INSTALL_EXIT. It is the zip's exe, and Setup.exe, which is never started.
    $compileFile = Join-Path $fakeBin 'compile.ps1'
    [IO.File]::WriteAllText($compileFile, @'
param($Dir)
$ErrorActionPreference = 'Stop'
foreach ($v in '9.8.7', '9.8.6') {
    Add-Type -OutputType ConsoleApplication -OutputAssembly (Join-Path $Dir "exe-$v.exe") -TypeDefinition ('[assembly: System.Reflection.AssemblyFileVersion("' + $v + '.0")] class P' + $v.Replace('.', '') + ' {
  static int Main(string[] a) {
    System.IO.File.AppendAllText(System.Environment.GetEnvironmentVariable("BW_FAKE_GH_LOG"), "installer" + (System.Environment.GetEnvironmentVariable("BLUETTI_UPDATE_KEY") == null ? "" : " KEY") + "\n");
    if (string.Join(" ", a) != "--install --dry-run") { System.Console.WriteLine("unexpected arguments"); return 9; }
    System.Console.WriteLine("dry run: nothing changed.");
    return int.Parse(System.Environment.GetEnvironmentVariable("BW_FAKE_INSTALL_EXIT"));
  } }')
}
'@)
    $said = & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File $compileFile -Dir $fakeBin 2>&1
    if ($LASTEXITCODE) { throw "the stand-in exes were not compiled: $said" }
}
catch { Write-Output "test-release: COULD NOT RUN: $($_.Exception.Message)"; exit 2 }

$script:failed = 0
$script:passed = 0
$script:n = 0
function Check([string] $name, [bool] $ok, [string] $detail = '') {
    if ($ok) { $script:passed++ } else { $script:failed++; Write-Output "FAIL  $name $detail" }
}
# The folder is $args[0], not a named parameter: a git flag like -d would bind to it by prefix.
function Invoke-TestGit { $at, $rest = $args; $said = & git -C $at -c user.name=test -c user.email=test@example.invalid @rest 2>&1; if ($LASTEXITCODE) { throw "git $rest failed in ${at}: $($said -join ' ')" } }

# A bare origin and a clone on main with version 9.8.7, its CHANGELOG section (unless -NoSection), its public keys and an
# install.ps1, pushed.
function New-World([switch] $NoSection, [string] $Version = '9.8.7') {
    $script:n++
    $root = Join-Path $base "case$script:n"
    $origin = Join-Path $root 'origin.git'
    $clone = Join-Path $root 'clone'
    $null = New-Item -ItemType Directory -Path $origin, (Join-Path $clone 'src\BluettiWatcher\Update')
    Invoke-TestGit $origin init --bare --quiet --initial-branch=main
    Invoke-TestGit $clone init --quiet --initial-branch=main
    [IO.File]::WriteAllText((Join-Path $clone 'src\BluettiWatcher\BluettiWatcher.csproj'), "<Project><PropertyGroup><Version>$Version</Version></PropertyGroup></Project>`n")
    $section = if ($NoSection) { '## [9.8.6] - 2026-01-01' } else { "## [$Version] - 2026-02-03" }
    [IO.File]::WriteAllText((Join-Path $clone 'CHANGELOG.md'), "# Changelog`n`n## [Unreleased]`n`n$section`n`n- a change`n")
    [IO.File]::WriteAllText((Join-Path $clone 'src\BluettiWatcher\Update\UpdateKeys.cs'), "    public const string Current = `"$($publics[0])`";`n    public const string Spare = `"$($publics[1])`";`n")
    [IO.File]::WriteAllText((Join-Path $clone 'install.ps1'), "[IO.File]::AppendAllText(`$env:BW_FAKE_GH_LOG, `"install.ps1``n`")`n")
    Invoke-TestGit $clone add -A
    Invoke-TestGit $clone commit --quiet -m 'first'
    Invoke-TestGit $clone remote add origin $origin
    Invoke-TestGit $clone push --quiet origin main
    @{ Root = $root; Origin = $origin; Clone = $clone; Head = (& git -C $clone rev-parse HEAD).Trim() }
}
# The release the fake gh serves: a zip with the exe and the clone's install.ps1, Setup.exe, and the .sha256 of each.
# -BadHash writes a wrong .sha256 for the zip, -Changed edits the script. -Setup: what is wrong with Setup.exe.
function New-Assets($w, [switch] $BadHash, [switch] $Changed, [ValidateSet('good', 'missing', 'no-sum', 'bad-hash', 'old-version')][string] $Setup = 'good') {
    $pkg = Join-Path $w.Root 'pkg'
    $assets = Join-Path $w.Root 'assets'
    $null = New-Item -ItemType Directory -Path (Join-Path $pkg 'bin'), $assets
    Copy-Item -LiteralPath (Join-Path $fakeBin 'exe-9.8.7.exe') -Destination (Join-Path $pkg 'bin\BluettiWatcher.exe')
    Copy-Item -LiteralPath (Join-Path $w.Clone 'install.ps1') -Destination $pkg
    if ($Changed) { [IO.File]::AppendAllText((Join-Path $pkg 'install.ps1'), "# more`n") }
    $zip = Join-Path $assets 'bluetti-watcher-9.8.7-win-x64.zip'
    Compress-Archive -Path "$pkg\*" -DestinationPath $zip
    $hash = if ($BadHash) { '0' * 64 } else { (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant() }
    [IO.File]::WriteAllText("$zip.sha256", "$hash  bluetti-watcher-9.8.7-win-x64.zip")
    if ($Setup -ne 'missing') {
        $exe = Join-Path $assets 'bluetti-watcher-9.8.7-setup.exe'
        Copy-Item -LiteralPath (Join-Path $fakeBin "exe-$(if ($Setup -eq 'old-version') { '9.8.6' } else { '9.8.7' }).exe") -Destination $exe
        $hash = if ($Setup -eq 'bad-hash') { '1' * 64 } else { (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant() }
        if ($Setup -ne 'no-sum') { [IO.File]::WriteAllText("$exe.sha256", "$hash  bluetti-watcher-9.8.7-setup.exe") }
    }
    $assets
}
# Calls = the gh verbs of the run and "installer", in their order.
function Invoke-Release($w, [string[]] $Extra = @(), [hashtable] $Env = @{}) {
    # The tagger: a CI runner has no git identity of its own.
    $vars = @{ BW_FAKE_GH_AUTH = 'yes'; BW_FAKE_GH_SHA = $w.Head; BW_FAKE_GH_CI = 'success'; BW_FAKE_GH_WATCH = '0'; BW_FAKE_GH_ASSETS = ''; BW_FAKE_GH_ATTEST = 'yes'; BW_FAKE_GH_SETUP_SHA = $w.Head; BW_FAKE_INSTALL_EXIT = '0'; BW_FAKE_GH_UPLOAD = 'yes'; BW_FAKE_GH_LOG = (Join-Path $base 'calls.log'); BLUETTI_UPDATE_KEY = $privates[0]; GIT_COMMITTER_NAME = 'test'; GIT_COMMITTER_EMAIL = 'test@example.invalid' }
    foreach ($k in $Env.Keys) { $vars[$k] = $Env[$k] }
    [IO.File]::WriteAllText($vars.BW_FAKE_GH_LOG, '')
    $saved = @{}
    $savedPath = $env:PATH
    try {
        foreach ($k in $vars.Keys) { $saved[$k] = [Environment]::GetEnvironmentVariable($k); [Environment]::SetEnvironmentVariable($k, $vars[$k]) }
        $env:PATH = "$fakeBin;$env:PATH"
        $out = @(& pwsh -NoProfile -NonInteractive -File $release -Repo $w.Clone @Extra 2>&1 | ForEach-Object { "$_" })
        $code = $LASTEXITCODE
    }
    finally {
        $env:PATH = $savedPath
        # $null passed to a .NET string turns into '': a variable that was not set is removed, never set empty.
        foreach ($k in $saved.Keys) { if ($null -eq $saved[$k]) { Remove-Item -LiteralPath "env:$k" -ErrorAction SilentlyContinue } else { [Environment]::SetEnvironmentVariable($k, $saved[$k]) } }
    }
    @{ Code = $code; Text = ($out -join "`n"); Calls = ([IO.File]::ReadAllLines($vars.BW_FAKE_GH_LOG) -join ', ') }
}
function Test-Tag($dir, [string] $tag = 'v9.8.7') { $null = & git -C $dir rev-parse -q --verify "refs/tags/$tag" 2>&1; $LASTEXITCODE -eq 0 }

try {
    # ---- dry run
    $w = New-World
    $r = Invoke-Release $w -Env @{ BLUETTI_UPDATE_KEY = '' }
    Check 'dry run, all checks pass, no key: exit 0, says what -Push would do and needs' ($r.Code -eq 0 -and $r.Text -match 'would tag v9\.8\.7' -and $r.Text -match 'none is set' -and $r.Text -notmatch 'FAIL') $r.Text
    Check 'dry run: no tag here or on origin' (-not (Test-Tag $w.Clone) -and -not (Test-Tag $w.Origin))
    $r = Invoke-Release $w -Env @{ BLUETTI_UPDATE_KEY = $privates[1] }
    Check 'dry run with the spare key: named, never shown' ($r.Code -eq 0 -and $r.Text -match 'is Spare of UpdateKeys\.cs' -and -not $r.Text.Contains($privates[1])) $r.Text

    $w = New-World
    [IO.File]::WriteAllText((Join-Path $w.Clone 'stray.txt'), 'x')
    $r = Invoke-Release $w
    Check 'an untracked file: exit 1, the tree check fails' ($r.Code -eq 1 -and $r.Text -match 'FAIL  the tree is clean \(1 changed or untracked') $r.Text

    $w = New-World
    [IO.File]::AppendAllText((Join-Path $w.Clone 'CHANGELOG.md'), "edit`n")
    $r = Invoke-Release $w
    Check 'a modified file: exit 1' ($r.Code -eq 1 -and $r.Text -match 'FAIL  the tree is clean') $r.Text

    $w = New-World -NoSection
    $r = Invoke-Release $w
    Check 'no CHANGELOG section for the csproj version: exit 1' ($r.Code -eq 1 -and $r.Text -match 'FAIL  CHANGELOG\.md has the section ## \[9\.8\.7\]') $r.Text

    $w = New-World
    Invoke-TestGit $w.Clone tag -a v9.8.7 -m old
    $r = Invoke-Release $w
    Check 'a local tag of that version: exit 1' ($r.Code -eq 1 -and $r.Text -match 'FAIL  the tag v9\.8\.7 is new \(it exists here:') $r.Text

    $w = New-World
    Invoke-TestGit $w.Clone tag -a v9.8.7 -m old
    Invoke-TestGit $w.Clone push --quiet origin v9.8.7
    Invoke-TestGit $w.Clone tag -d v9.8.7
    $r = Invoke-Release $w
    # The fetch brings the tag here too: either way it is named and the run fails.
    Check 'the tag on origin only: exit 1' ($r.Code -eq 1 -and $r.Text -match 'it exists (here and )?on origin') $r.Text

    $w = New-World
    $other = Join-Path $w.Root 'other'
    Invoke-TestGit $w.Root clone --quiet $w.Origin $other
    [IO.File]::WriteAllText((Join-Path $other 'more.txt'), 'x')
    Invoke-TestGit $other add -A
    Invoke-TestGit $other commit --quiet -m 'more'
    Invoke-TestGit $other push --quiet origin main
    $r = Invoke-Release $w
    Check 'origin/main moved on: exit 1, HEAD is not origin/main' ($r.Code -eq 1 -and $r.Text -match 'FAIL  HEAD \w+ is origin/main \(that is') $r.Text

    $w = New-World
    Invoke-TestGit $w.Clone switch --quiet -c topic
    $r = Invoke-Release $w
    Check 'not on main: exit 1' ($r.Code -eq 1 -and $r.Text -match 'FAIL  on the branch main \(HEAD is on topic\)') $r.Text

    # ---- the CI of main: a release over a red, unfinished or missing run is refused
    $w = New-World
    $assets = New-Assets $w
    foreach ($c in @(
            @{ Name = 'failed'; Ci = 'failure'; Exit = 1; Says = 'FAIL  the CI run 7 of \w{7} on main passed \(failure: gh run view 7 --log-failed\)' }
            @{ Name = 'cancelled'; Ci = 'cancelled'; Exit = 1; Says = 'FAIL  the CI run 7 of \w{7} on main passed \(cancelled:' }
            @{ Name = 'none for the commit'; Ci = 'none'; Exit = 1; Says = 'FAIL  \w{7} has a CI run on main \(start one: gh workflow run ci\.yml --ref main\)' }
            @{ Name = 'asked in vain'; Ci = 'error'; Exit = 2; Says = 'COULD NOT RUN: the CI of \w{7} on main is unknown: HTTP 502' }
            @{ Name = 'running, then failed'; Ci = 'running,failure'; Exit = 1; Says = 'FAIL  the CI run 7 of \w{7} on main passed \(failure:' }
        )) {
        $r = Invoke-Release $w -Extra @('-Push', '-CiPollSec', '1', '-FindRunSec', '1') -Env @{ BW_FAKE_GH_ASSETS = $assets; BW_FAKE_GH_CI = $c.Ci }
        Check "-Push, the CI of main $($c.Name): exit $($c.Exit), nothing tagged or pushed" ($r.Code -eq $c.Exit -and $r.Text -match $c.Says -and -not (Test-Tag $w.Clone) -and -not (Test-Tag $w.Origin)) $r.Text
    }
    $r = Invoke-Release $w -Env @{ BW_FAKE_GH_CI = 'running' }
    Check 'dry run while the CI of main runs: exit 1, does not wait' ($r.Code -eq 1 -and $r.Text -match 'FAIL  the CI run 7 of \w{7} on main passed \(it is still running\)') $r.Text
    $r = Invoke-Release $w -Extra @('-Push', '-CiPollSec', '1') -Env @{ BW_FAKE_GH_ASSETS = $assets; BW_FAKE_GH_CI = 'none,running,after-failure-success' }
    Check '-Push, the CI of main starts, runs and passes: waited for, the newest run counts, then tagged' ($r.Code -eq 0 -and $r.Calls -cmatch '^auth status, run list ci, run list ci, run list ci, run list, run watch' -and (Test-Tag $w.Origin)) "$($r.Text) $($r.Calls)"

    # ---- could not run
    $w = New-World
    [IO.File]::WriteAllText((Join-Path $w.Clone 'src\BluettiWatcher\BluettiWatcher.csproj'), "<Project />`n")
    Invoke-TestGit $w.Clone commit --quiet -am 'no version'
    $r = Invoke-Release $w
    Check 'no version in the csproj: exit 2' ($r.Code -eq 2 -and $r.Text -match 'COULD NOT RUN: no <Version>') $r.Text

    $notRepo = Join-Path $base 'not-a-repo'
    $null = New-Item -ItemType Directory -Path $notRepo
    $r = Invoke-Release @{ Clone = $notRepo; Head = '' }
    Check 'not a git checkout: exit 2' ($r.Code -eq 2 -and $r.Text -match 'COULD NOT RUN: .* is not a git checkout') $r.Text

    $w = New-World
    $r = Invoke-Release $w -Extra @('-Push') -Env @{ BW_FAKE_GH_AUTH = 'no' }
    Check '-Push, gh not signed in: exit 2, no tag' ($r.Code -eq 2 -and $r.Text -match 'gh is not signed in' -and -not (Test-Tag $w.Clone)) $r.Text
    $r = Invoke-Release $w -Extra @('-Push') -Env @{ BLUETTI_UPDATE_KEY = '' }
    Check '-Push without the key: exit 2, no tag' ($r.Code -eq 2 -and $r.Text -match 'BLUETTI_UPDATE_KEY is not set' -and -not (Test-Tag $w.Clone) -and -not (Test-Tag $w.Origin)) $r.Text
    $r = Invoke-Release $w -Extra @('-Push') -Env @{ BLUETTI_UPDATE_KEY = $privates[2] }
    Check '-Push with a key the exe does not know: exit 2, no tag, the key not shown' ($r.Code -eq 2 -and $r.Text -match 'neither Current nor Spare' -and -not $r.Text.Contains($privates[2]) -and -not (Test-Tag $w.Clone) -and -not (Test-Tag $w.Origin)) $r.Text
    $r = Invoke-Release $w -Extra @('-Push', '-SignOnly')
    Check '-Push with -SignOnly: exit 2, no tag' ($r.Code -eq 2 -and -not (Test-Tag $w.Clone)) $r.Text

    # ---- -Push
    $w = New-World
    [IO.File]::WriteAllText((Join-Path $w.Clone 'stray.txt'), 'x')
    $r = Invoke-Release $w -Extra @('-Push')
    Check '-Push with a failed check: exit 1, nothing tagged or pushed' ($r.Code -eq 1 -and $r.Text -match 'nothing was tagged or pushed' -and -not (Test-Tag $w.Clone) -and -not (Test-Tag $w.Origin)) $r.Text

    $w = New-World
    $assets = New-Assets $w
    $r = Invoke-Release $w -Extra @('-Push') -Env @{ BW_FAKE_GH_ASSETS = $assets }
    Check '-Push: exit 0, the annotated tag on origin at HEAD, hash and install dry run verified' ($r.Code -eq 0 -and (Test-Tag $w.Origin) -and (& git -C $w.Origin cat-file -t v9.8.7) -eq 'tag' -and (& git -C $w.Origin rev-parse 'v9.8.7^{commit}') -eq $w.Head -and $r.Text -match 'matches its \.sha256' -and $r.Text -match 'install: dry run: nothing changed' -and $r.Text -match 'is out, verified and signed') $r.Text
    $signer = Open-UpdateKey $privates[0]
    $zip = Join-Path $assets 'bluetti-watcher-9.8.7-win-x64.zip'
    $signed = Join-Path $assets 'update.json'
    Check '-Push: the uploaded update.json is signed with the key and names the zip' (Test-UpdateManifest $signed $zip 9.8.7 $signer)
    Check '-Push: attested before the installer ran, uploaded after it, no program saw the key' ($r.Calls -ceq 'auth status, run list ci, run list, run watch, release download, attestation verify, attestation verify, installer, release upload') $r.Calls
    Check '-Push: the private key is not in the output' (-not $r.Text.Contains($privates[0]))

    # ---- -SignOnly, on the release above
    $before = [IO.File]::ReadAllText($signed)
    $r = Invoke-Release $w -Extra @('-SignOnly') -Env @{ BW_FAKE_GH_ASSETS = $assets }
    Check '-SignOnly on a signed release: exit 0, verified again, its update.json stays' ($r.Code -eq 0 -and $r.Text -match 'it stays' -and $r.Calls -ceq 'auth status, release download, attestation verify, attestation verify, installer' -and [IO.File]::ReadAllText($signed) -ceq $before) "$($r.Text) $($r.Calls)"
    $r = Invoke-Release $w -Extra @('-SignOnly') -Env @{ BW_FAKE_GH_ASSETS = $assets; BLUETTI_UPDATE_KEY = $privates[1] }
    Check '-SignOnly with the other key: signed anew with that one' ($r.Code -eq 0 -and (Test-UpdateManifest $signed $zip 9.8.7 (Open-UpdateKey $privates[1]))) $r.Text
    Remove-Item -LiteralPath $signed
    $r = Invoke-Release $w -Extra @('-SignOnly') -Env @{ BW_FAKE_GH_ASSETS = $assets; BW_FAKE_GH_UPLOAD = 'no' }
    Check '-SignOnly, the upload fails: exit 1, says how to repeat' ($r.Code -eq 1 -and $r.Text -match 'HTTP 502 \(once that is settled: tools/release\.ps1 -SignOnly\)') $r.Text
    [IO.File]::WriteAllText((Join-Path $w.Clone 'later.txt'), 'x')
    Invoke-TestGit $w.Clone add later.txt
    Invoke-TestGit $w.Clone commit --quiet -m 'later'
    $r = Invoke-Release $w -Extra @('-SignOnly') -Env @{ BW_FAKE_GH_ASSETS = $assets }
    Check '-SignOnly, HEAD past the tag: exit 1, says how to get there, nothing downloaded' ($r.Code -eq 1 -and $r.Text -match 'FAIL  HEAD is the commit of v9\.8\.7 \(git switch --detach v9\.8\.7\)' -and $r.Calls -ceq 'auth status') "$($r.Text) $($r.Calls)"
    Invoke-TestGit $w.Clone switch --quiet --detach v9.8.7
    $r = Invoke-Release $w -Extra @('-SignOnly') -Env @{ BW_FAKE_GH_ASSETS = $assets }
    Check '-SignOnly at the tag, no update.json yet: exit 0, signed and uploaded' ($r.Code -eq 0 -and (Test-UpdateManifest $signed $zip 9.8.7 $signer)) $r.Text

    $w = New-World
    $r = Invoke-Release $w -Extra @('-SignOnly')
    Check '-SignOnly without the tag: exit 1, no tag made' ($r.Code -eq 1 -and $r.Text -match 'FAIL  the tag v9\.8\.7 is one commit here and on origin \(it is missing here\)' -and -not (Test-Tag $w.Clone)) $r.Text

    # ---- -Push, a release that is not good
    $w = New-World
    $r = Invoke-Release $w -Extra @('-Push') -Env @{ BW_FAKE_GH_ASSETS = (New-Assets $w -BadHash) }
    Check '-Push, the .sha256 does not match the zip: exit 1' ($r.Code -eq 1 -and $r.Text -match 'its \.sha256 says 0{64}' -and $r.Text -notmatch 'is out, verified') $r.Text

    $w = New-World
    $r = Invoke-Release $w -Extra @('-Push') -Env @{ BW_FAKE_GH_ASSETS = (New-Assets $w); BW_FAKE_GH_WATCH = '1' }
    Check '-Push, the release run failed: exit 1, nothing downloaded' ($r.Code -eq 1 -and $r.Text -match 'the release\.yml run 42 failed' -and $r.Text -notmatch 'sha256') $r.Text

    $w = New-World
    $r = Invoke-Release $w -Extra @('-Push') -Env @{ BW_FAKE_GH_ASSETS = (New-Assets $w); BW_FAKE_GH_ATTEST = 'no' }
    Check '-Push, no attestation: exit 1, nothing of the zip run, nothing uploaded' ($r.Code -eq 1 -and $r.Text -match 'no valid build attestation' -and $r.Calls -match 'attestation verify$') "$($r.Text) $($r.Calls)"

    $w = New-World
    $r = Invoke-Release $w -Extra @('-Push') -Env @{ BW_FAKE_GH_ASSETS = (New-Assets $w -Changed) }
    Check '-Push, a script that is not the commit''s: exit 1, nothing of the zip run, nothing uploaded' ($r.Code -eq 1 -and $r.Text -match 'not those of v9\.8\.7: install\.ps1' -and $r.Calls -match 'attestation verify$') "$($r.Text) $($r.Calls)"

    $w = New-World
    $r = Invoke-Release $w -Extra @('-Push') -Env @{ BW_FAKE_GH_ASSETS = (New-Assets $w); BW_FAKE_INSTALL_EXIT = '1' }
    Check '-Push, the install dry run of the zip fails: exit 1, nothing signed' ($r.Code -eq 1 -and $r.Text -match 'BluettiWatcher\.exe --install --dry-run exited 1' -and $r.Calls -match 'installer$') "$($r.Text) $($r.Calls)"

    # ---- -SignOnly, a Setup.exe that is not good: nothing of the release is run or signed
    $w = New-World
    Invoke-TestGit $w.Clone tag -a v9.8.7 -m release
    Invoke-TestGit $w.Clone push --quiet origin v9.8.7
    foreach ($c in @(
            @{ Name = 'Setup.exe missing'; Setup = 'missing'; Says = 'must carry one bluetti-watcher-9\.8\.7-setup\.exe and its \.sha256; it has 0 and 0' }
            @{ Name = 'Setup.exe without its .sha256'; Setup = 'no-sum'; Says = 'must carry one bluetti-watcher-9\.8\.7-setup\.exe and its \.sha256; it has 1 and 0' }
            @{ Name = 'the .sha256 does not match Setup.exe'; Setup = 'bad-hash'; Says = 'the hash of bluetti-watcher-9\.8\.7-setup\.exe is \w{64}, its \.sha256 says 1{64}' }
            @{ Name = 'no attestation of Setup.exe'; Setup = 'good'; Sha = ''; Says = 'no valid build attestation of bluetti-watcher-9\.8\.7-setup\.exe' }
            @{ Name = 'Setup.exe attested from another commit'; Setup = 'good'; Sha = 'a' * 40; Says = 'no valid build attestation of bluetti-watcher-9\.8\.7-setup\.exe' }
            @{ Name = 'Setup.exe of another version'; Setup = 'old-version'; Says = 'the file version of bluetti-watcher-9\.8\.7-setup\.exe is 9\.8\.6\.0, not 9\.8\.7' }
        )) {
        $at = @{ Root = (Join-Path $w.Root ($c.Name -replace '\W', '-')); Clone = $w.Clone; Head = $w.Head }
        $with = @{ BW_FAKE_GH_ASSETS = (New-Assets $at -Setup $c.Setup) }
        if ($c.ContainsKey('Sha')) { $with.BW_FAKE_GH_SETUP_SHA = $c.Sha }
        $r = Invoke-Release $at -Extra @('-SignOnly') -Env $with
        Check "$($c.Name): exit 1, nothing of the release run, nothing signed" ($r.Code -eq 1 -and $r.Text -match $c.Says -and $r.Calls -notmatch 'install|upload') "$($r.Text) $($r.Calls)"
    }

    # ---- service-exe.ps1: a console exe copied with the GUI subsystem, the original untouched
    . (Join-Path $PSScriptRoot 'service-exe.ps1')
    $twinDir = Join-Path $base 'twin'
    $null = New-Item -ItemType Directory -Path $twinDir
    $console = Join-Path $twinDir 'BluettiWatcher.exe'
    $service = Join-Path $twinDir 'BluettiWatcherService.exe'
    Copy-Item -LiteralPath (Join-Path $fakeBin 'exe-9.8.7.exe') -Destination $console
    $wrote = New-WatcherServiceExe -Dir $twinDir
    $was = [IO.File]::ReadAllBytes($console)
    $is = [IO.File]::ReadAllBytes($service)
    $at = [BitConverter]::ToInt32($was, 0x3C) + 24 + 68
    $differ = @(for ($i = 0; $i -lt $was.Length; $i++) { if ($was[$i] -ne $is[$i]) { $i } })
    Check 'service exe: only the subsystem differs, console (3) to GUI (2)' ($wrote -and $was.Length -eq $is.Length -and ($differ -join ',') -eq "$at" -and $was[$at] -eq 3 -and $is[$at] -eq 2) "wrote $wrote, differ $differ"
    [IO.File]::WriteAllText($service, 'there')
    Check 'service exe: one that is there stays' (-not (New-WatcherServiceExe -Dir $twinDir) -and [IO.File]::ReadAllText($service) -ceq 'there')
    [IO.File]::Delete($service)
    [IO.File]::WriteAllText($console, 'MZ but nothing else')
    $said = try { $null = New-WatcherServiceExe -Dir $twinDir; '' } catch { $_.Exception.Message }
    Check 'service exe: a file that is no Windows exe is refused, nothing written' ($said -match 'not a Windows exe' -and -not (Test-Path -LiteralPath $service)) $said

    # ---- package.ps1: the service's exe in the zip
    $pkg = Join-Path $base 'dist\pkg'
    $twin = Join-Path $pkg 'bin\BluettiWatcherService.exe'
    $null = New-Item -ItemType Directory -Path (Join-Path $pkg 'bin')
    Copy-Item -LiteralPath (Join-Path $fakeBin 'exe-9.8.7.exe') -Destination (Join-Path $pkg 'bin\BluettiWatcher.exe')
    $pack = { $out = @(& pwsh -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'package.ps1') -Pkg $pkg -Version 9.8.7 -Ref v9.8.7 -Repository owner/name 2>&1 | ForEach-Object { "$_" }); @{ Code = $LASTEXITCODE; Text = ($out -join "`n"); Last = "$($out | Select-Object -Last 1)" } }
    Copy-Item -LiteralPath (Join-Path $fakeBin 'exe-9.8.6.exe') -Destination $twin
    $r = & $pack
    Check 'package: a BluettiWatcherService.exe of another build: exit 1, no zip' ($r.Code -eq 1 -and $r.Text -match 'BluettiWatcherService\.exe is not the published BluettiWatcher\.exe' -and -not (Test-Path -LiteralPath (Join-Path $base 'dist\bluetti-watcher-9.8.7-win-x64.zip'))) $r.Text
    Remove-Item -LiteralPath $twin
    $r = & $pack
    $names = if ($r.Code -eq 0) { $z = [IO.Compression.ZipFile]::OpenRead($r.Last); try { @($z.Entries.FullName) -replace '\\', '/' } finally { $z.Dispose() } }
    $want = 'bin/BluettiWatcher.exe', 'bin/BluettiWatcherService.exe', 'install.ps1', 'tools/broker-task.ps1', 'tools/update-run.ps1', 'power-mode/power-mode.ps1', 'power-mode/power-mode-end.ps1', 'power-mode/power-mode-flag.ps1'
    $gone = @($want | Where-Object { $_ -notin $names })
    Check 'package: the zip holds both exes, install.ps1 with its tool, update-run.ps1 and power-mode' ($r.Code -eq 0 -and -not $gone) "missing: $($gone -join ', ') $($r.Text)"

    # ---- release.yml: the rights to publish, and the hand-over between its jobs by the two scripts in it
    $workflow = [IO.File]::ReadAllText((Join-Path (Split-Path $PSScriptRoot -Parent) '.github/workflows/release.yml')).Replace("`r`n", "`n")
    $before, $jobs = $workflow -split '(?m)^jobs:\n', 2
    $build, $publish = $jobs -split '(?m)^  release:\n', 2
    Check 'release.yml: no right to publish outside the job that publishes' ("$before$build" -match '(?m)^permissions:\n  contents: read\n\n' -and "$before$build" -notmatch ': write')
    $code = "$publish" -replace '(?m)^\s*#.*$'
    Check 'release.yml: that job runs nothing of the repository and nothing that was built' ($code -match 'contents: write' -and $code -notmatch 'checkout|tools/|dotnet|bin/|\.ps1|Start-Process|(?m)^\s*& ')
    # The script of a step: its lines under "run: |", up to the next step.
    $script = { param($Job, $Id) [regex]::Match($Job, "(?m)^        id: $Id\n(?:(?!^      - ).*\n)*?        run: \|\n((?:          .*\n|\n)+)").Groups[1].Value -replace '(?m)^          ' }
    $hand = Join-Path $base 'hand-over'
    $null = New-Item -ItemType Directory -Path (Join-Path $hand 'dist')
    $names = 'bluetti-watcher-9.8.7-win-x64.zip', 'bluetti-watcher-9.8.7-win-x64.zip.sha256', 'bluetti-watcher-9.8.7-setup.exe', 'bluetti-watcher-9.8.7-setup.exe.sha256', 'release-notes.md'
    foreach ($n in $names) { [IO.File]::WriteAllText((Join-Path $hand "dist/$n"), $n) }
    [IO.File]::WriteAllText((Join-Path $hand 'build.ps1'), (& $script $build 'files'))
    [IO.File]::WriteAllText((Join-Path $hand 'publish.ps1'), (& $script $publish 'files'))
    $step = {
        param($File, [hashtable] $Env)
        $Env.GITHUB_OUTPUT = Join-Path $hand 'output.txt'
        [IO.File]::WriteAllText($Env.GITHUB_OUTPUT, '')
        $start = [Diagnostics.ProcessStartInfo]::new([Environment]::ProcessPath, [string[]]('-NoProfile', '-NonInteractive', '-File', $File))
        $start.WorkingDirectory = $hand
        $start.RedirectStandardOutput = $true
        $start.CreateNoWindow = $true
        foreach ($k in $Env.Keys) { $start.Environment[$k] = $Env[$k] }
        $p = [Diagnostics.Process]::Start($start)
        $text = $p.StandardOutput.ReadToEnd()
        $p.WaitForExit()
        @{ Code = $p.ExitCode; Text = $text; Output = [IO.File]::ReadAllText($Env.GITHUB_OUTPUT).Trim() }
    }
    $made = & $step 'build.ps1' @{ ZIP = "dist/$($names[0])"; SETUP = "dist/$($names[2])" }
    $listed = $made.Output -replace '^files='
    $r = & $step 'publish.ps1' @{ FILES = $listed }
    Check 'release.yml: the files of the build pass and are named' ($r.Code -eq 0 -and $r.Output -match "^zip=dist/$([regex]::Escape($names[0]))\r?\nsetup=dist/$([regex]::Escape($names[2]))$") "$($r.Text) $($r.Output)"
    $r = & $step 'publish.ps1' @{ FILES = '' }
    Check 'release.yml: no hashes from the build: stopped' ($r.Code -eq 1 -and -not $r.Output) $r.Text
    [IO.File]::WriteAllText((Join-Path $hand 'dist/more.exe'), 'x')
    $r = & $step 'publish.ps1' @{ FILES = $listed }
    Check 'release.yml: a file more than the build made: stopped, named' ($r.Code -eq 1 -and $r.Text -match ': more\.exe' -and -not $r.Output) $r.Text
    [IO.File]::Delete((Join-Path $hand 'dist/more.exe'))
    [IO.File]::AppendAllText((Join-Path $hand "dist/$($names[2])"), 'x')
    $r = & $step 'publish.ps1' @{ FILES = $listed }
    Check 'release.yml: a changed Setup.exe: stopped, named' ($r.Code -eq 1 -and $r.Text -match ': bluetti-watcher-9\.8\.7-setup\.exe\s*$' -and -not $r.Output) $r.Text
}
catch {
    Write-Output "FAIL  unexpected: $($_.Exception.Message) at $($_.InvocationInfo.ScriptLineNumber)"
    $script:failed++
}
finally {
    Remove-Item -LiteralPath $base -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Output "test-release: $script:passed passed, $script:failed failed"
if ($script:failed -gt 0) { exit 1 }
if ($script:passed -eq 0) { exit 2 }
exit 0
