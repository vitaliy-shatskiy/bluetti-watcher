<#
release.ps1 - cut a release from main: DRY RUN by default, prints each check and what -Push would do, changes nothing.

  pwsh -NoProfile -File tools/release.ps1           dry run: the checks, then what would happen
  pwsh -NoProfile -File tools/release.ps1 -Push     tag, push the tag, wait for the release, verify it, sign it
  pwsh -NoProfile -File tools/release.ps1 -SignOnly verify and sign the release of a tag that exists already

Checks (dry run and -Push): the branch is main, the tree is clean (untracked files count), HEAD is origin/main after a
fetch, the version in src/BluettiWatcher/BluettiWatcher.csproj has its "## [X.Y.Z] - YYYY-MM-DD" section in CHANGELOG.md
(the release notes are that section), the tag vX.Y.Z exists neither here nor on origin, and the newest ci.yml run of HEAD on
main passed: a red, cancelled or missing one stops the release, and -Push waits for one that still runs.

-Push, only when every check passed: the annotated tag vX.Y.Z on HEAD, pushed to origin (that starts release.yml); the
release.yml run for HEAD watched to its end (gh run watch); then the release is verified and signed:
  1. its zip, its Setup.exe and the .sha256 of each downloaded (gh release download), the hashes compared;
  2. the GitHub build attestation of both: made in this repository by release.yml from the tagged commit; the file version
     of Setup.exe is the tag's. Setup.exe is never started here;
  3. the zip unpacked into a temp folder, its scripts compared with the tagged commit's;
  4. its exe run as bin\BluettiWatcher.exe --install --dry-run (it reads this PC's install and changes nothing); nothing of
     the release runs earlier;
  5. update.json written for the zip, signed (tools/update-sign.ps1) and uploaded to the release. A release without it is
     offered by no installed service.
-SignOnly does those five steps for the tag of the csproj's version, when the run or a step after it failed. It wants a
clean tree at the tagged commit (git switch --detach vX.Y.Z). Safe to repeat: an update.json that this key signed for
this zip stays, with its date.

All need gh, signed in; these two also the private key in BLUETTI_UPDATE_KEY, its public half a constant of
src/BluettiWatcher/Update/UpdateKeys.cs; without it -Push stops before it tags. The key is taken out of the environment
first: no program started here gets it. A dry run with a key set says which constant it belongs to.

Exit: 0 every check passed (with -Push and -SignOnly the release is verified and signed) · 1 a check failed · 2 could not
run (no git, no gh or not signed in, no usable key, the fetch failed, no version in the csproj).
#>
[CmdletBinding()]
param(
    [switch] $Push,
    [switch] $SignOnly,
    [string] $Repo = (Split-Path -Parent $PSScriptRoot),
    # The repository the exe asks for updates; named in every gh call, whatever gh's own default is.
    [string] $GitHubRepo = 'vitaliy-shatskiy/bluetti-watcher',
    [string] $Remote = 'origin',
    [string] $Branch = 'main',
    [int] $FindRunSec = 120,
    [int] $CiPollSec = 15,
    [int] $CiWaitMin = 60
)
$ErrorActionPreference = 'Stop'
$script:failed = 0
$script:tagged = $false
$keyText = $env:BLUETTI_UPDATE_KEY
Remove-Item -LiteralPath env:BLUETTI_UPDATE_KEY -ErrorAction Ignore

function Write-Check([bool] $ok, [string] $text) {
    if ($ok) { Write-Output "ok    $text" } else { $script:failed++; Write-Output "FAIL  $text" }
}
function Stop-Release([int] $code, [string] $text) { Write-Output "release: $text"; exit $code }

# git with its output as lines and its exit code; never throws on a non-zero exit (that is information here).
function Invoke-Git {
    $PSNativeCommandUseErrorActionPreference = $false
    $out = @(& git -C $Repo @args 2>&1 | ForEach-Object { "$_" })
    @{ Code = $LASTEXITCODE; Out = $out; Text = ($out -join "`n").Trim() }
}
function Invoke-Gh {
    $PSNativeCommandUseErrorActionPreference = $false
    Push-Location -LiteralPath $Repo
    try { $out = @(& gh @args 2>&1 | ForEach-Object { "$_" }) } finally { Pop-Location }
    @{ Code = $LASTEXITCODE; Out = $out; Text = ($out -join "`n").Trim() }
}

# ---- what this run needs before any check
if ($Push -and $SignOnly) { Stop-Release 2 'COULD NOT RUN: -Push signs too; -SignOnly is for a tag that exists already' }
$acts = $Push -or $SignOnly
try {
    . (Join-Path $PSScriptRoot 'update-sign.ps1')
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) { Stop-Release 2 'COULD NOT RUN: git is not on PATH' }
    if ((Invoke-Git rev-parse --is-inside-work-tree).Text -ne 'true') { Stop-Release 2 "COULD NOT RUN: $Repo is not a git checkout" }
    $csproj = Join-Path $Repo 'src\BluettiWatcher\BluettiWatcher.csproj'
    $changelog = Join-Path $Repo 'CHANGELOG.md'
    $m = if (Test-Path -LiteralPath $csproj) { [regex]::Match([IO.File]::ReadAllText($csproj), '<Version>(\d+\.\d+\.\d+)</Version>') }
    if (-not $m -or -not $m.Success) { Stop-Release 2 "COULD NOT RUN: no <Version>X.Y.Z</Version> in $csproj" }
    $version = $m.Groups[1].Value
    $tag = "v$version"
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { Stop-Release 2 'COULD NOT RUN: gh is not on PATH (it asks for the CI of the commit, watches the release run, downloads the release and uploads update.json)' }
    $auth = Invoke-Gh auth status
    if ($auth.Code -ne 0) { Stop-Release 2 "COULD NOT RUN: gh is not signed in ($($auth.Out | Select-Object -First 1))" }
    if ($acts -or $keyText) {
        $key = Open-UpdateKey $keyText
        $keysFile = Join-Path $Repo 'src\BluettiWatcher\Update\UpdateKeys.cs'
        $keyName = Get-UpdateKeyName $key $keysFile
        if (-not $keyName) { Stop-Release 2 "COULD NOT RUN: the key in BLUETTI_UPDATE_KEY is neither Current nor Spare of ${keysFile}: no installed service would accept its signature" }
    }
    $fetch = Invoke-Git fetch --quiet --tags $Remote $Branch
    if ($fetch.Code -ne 0) { Stop-Release 2 "COULD NOT RUN: git fetch $Remote $Branch failed: $($fetch.Text)" }
}
catch { Stop-Release 2 "COULD NOT RUN: $($_.Exception.Message)" }

# The newest ci.yml run of HEAD on the branch; $null when there is none. An older one that failed is settled by it.
function Get-CiRun {
    $list = Invoke-Gh run list --repo $GitHubRepo --workflow ci.yml --branch $Branch --commit $head --limit 20 --json 'databaseId,status,conclusion'
    if ($list.Code -ne 0) { Stop-Release 2 "COULD NOT RUN: the CI of $($head.Substring(0, 7)) on $Branch is unknown: $($list.Text)" }
    $list.Text | ConvertFrom-Json | Sort-Object databaseId -Descending | Select-Object -First 1
}
# release.yml runs the same tests, but a flaky one can pass there while the branch stays red: 2.2.0 went out that way.
# -Wait: a run that the merge has only just started is waited for.
function Test-BranchCi([switch] $Wait) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $said = $false
    while ($true) {
        $run = Get-CiRun
        if ($run -and $run.status -eq 'completed') { break }
        if (-not $Wait -or $clock.Elapsed.TotalSeconds -ge $(if ($run) { $CiWaitMin * 60 } else { $FindRunSec })) { break }
        if ($run -and -not $said) { $said = $true; Write-Output "      waiting for the CI run $($run.databaseId) of $Branch" }
        Start-Sleep -Seconds $CiPollSec
    }
    if (-not $run) { Write-Check $false "$($head.Substring(0, 7)) has a CI run on $Branch (start one: gh workflow run ci.yml --ref $Branch)"; return }
    $why = if ($run.status -ne 'completed') { ' (it is still running)' } elseif ($run.conclusion -ne 'success') { " ($($run.conclusion): gh run view $($run.databaseId) --log-failed)" }
    Write-Check (-not $why) "the CI run $($run.databaseId) of $($head.Substring(0, 7)) on $Branch passed$why"
}

# ---- the checks
Write-Output "release: version $version (tag $tag) from $csproj"
if ($keyName) { Write-Output "ok    the key in BLUETTI_UPDATE_KEY is $keyName of UpdateKeys.cs" }
$dirty = (Invoke-Git status --porcelain --untracked-files=all).Out | Where-Object { $_ }
Write-Check (-not $dirty) "the tree is clean$(if ($dirty) { " ($(@($dirty).Count) changed or untracked: $((@($dirty) | Select-Object -First 3) -join '; '))" })"
$head = (Invoke-Git rev-parse HEAD).Text
$local = Invoke-Git rev-parse -q --verify "refs/tags/$tag^{commit}"
$localTag = $local.Code -eq 0
# An annotated tag has two lines: the tag's own object, then (^{}) the commit it names.
$remoteTags = Invoke-Git ls-remote --tags $Remote "refs/tags/$tag" "refs/tags/$tag^{}"
if ($remoteTags.Code -ne 0) { Stop-Release 2 "COULD NOT RUN: git ls-remote $Remote failed: $($remoteTags.Text)" }
$remoteTag = [bool]$remoteTags.Text

if ($SignOnly) {
    $remoteCommit = "$($remoteTags.Out | Where-Object { $_ -match '^[0-9a-f]{40,}\t' } | Select-Object -Last 1)".Split("`t")[0]
    Write-Check ($localTag -and $local.Text -ceq $remoteCommit) "the tag $tag is one commit here and on $Remote$(if (-not $localTag -or -not $remoteTag) { " (it is missing $(if ($localTag) { "on $Remote" } else { 'here' }))" })"
    Write-Check ($localTag -and $local.Text -ceq $head) "HEAD is the commit of $tag$(if ($localTag -and $local.Text -cne $head) { " (git switch --detach $tag)" })"
}
else {
    $branchNow = (Invoke-Git rev-parse --abbrev-ref HEAD).Text
    Write-Check ($branchNow -ceq $Branch) "on the branch $Branch$(if ($branchNow -cne $Branch) { " (HEAD is on $branchNow)" })"
    $upstream = Invoke-Git rev-parse "refs/remotes/$Remote/$Branch"
    Write-Check ($upstream.Code -eq 0 -and $upstream.Text -eq $head) "HEAD $($head.Substring(0, [Math]::Min(7, $head.Length))) is $Remote/$Branch$(if ($upstream.Code -ne 0) { ' (no such remote branch)' } elseif ($upstream.Text -ne $head) { " (that is $($upstream.Text.Substring(0, 7)): pull or push first)" })"
    $section = if (Test-Path -LiteralPath $changelog) { [regex]::IsMatch([IO.File]::ReadAllText($changelog), "(?m)^## \[$([regex]::Escape($version))\] - \d{4}-\d{2}-\d{2}\s*$") } else { $false }
    Write-Check $section "CHANGELOG.md has the section ## [$version] - <date>"
    Write-Check (-not $localTag -and -not $remoteTag) "the tag $tag is new$(if ($localTag -or $remoteTag) { " (it exists $(@($(if ($localTag) { 'here' }), $(if ($remoteTag) { "on $Remote" }) | Where-Object { $_ }) -join ' and '): bump the version)" })"
    Test-BranchCi -Wait:($Push -and -not $script:failed)
}

if (-not $acts) {
    Write-Output "would tag $tag (annotated) on $head and push it to ${Remote}: release.yml builds and publishes the release"
    Write-Output 'would watch the release.yml run for that commit to its end (gh run watch)'
    Write-Output "would download bluetti-watcher-$version-win-x64.zip, bluetti-watcher-$version-setup.exe and the .sha256 of each (gh release download $tag), compare the hashes, check both build attestations and the file version of Setup.exe"
    Write-Output "would unpack the zip, compare its scripts with that commit's and run its bin\BluettiWatcher.exe --install --dry-run"
    Write-Output "would sign update.json and upload it to the release$(if (-not $keyName) { ' (-Push needs the private key in BLUETTI_UPDATE_KEY; none is set)' })"
    Write-Output "dry run: nothing changed.$(if (-not $script:failed) { ' Run with -Push to release.' })"
    exit $(if ($script:failed) { 1 } else { 0 })
}
if ($script:failed) { Stop-Release 1 "$script:failed check(s) failed: nothing was $(if ($Push) { 'tagged or pushed' } else { 'signed or uploaded' })" }

# ---- -Push and -SignOnly: with the tag out a failure is a failed release (1), never "did not run"
$repeat = "(once that is settled: tools/release.ps1 -SignOnly)"

# The tag pushed and its release.yml run watched to the end.
function Start-ReleaseRun {
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'the script is a dry run without -Push')]
    param()
    $made = Invoke-Git tag -a $tag -m "Bluetti Watcher $version" $head
    if ($made.Code -ne 0) { Stop-Release 1 "git tag $tag failed: $($made.Text)" }
    $sent = Invoke-Git push $Remote "refs/tags/$tag"
    if ($sent.Code -ne 0) { Stop-Release 1 "git push $Remote $tag failed: $($sent.Text) (the local tag stays; delete it with git tag -d $tag)" }
    $script:tagged = $true
    Write-Output "do    tagged $tag on $head and pushed it to $Remote"

    # The run appears a few seconds after the push: found by the tagged commit, bounded.
    $deadline = [DateTime]::UtcNow.AddSeconds($FindRunSec)
    $runId = $null
    while (-not $runId) {
        $list = Invoke-Gh run list --repo $GitHubRepo --workflow release.yml --event push --limit 20 --json 'databaseId,headSha'
        if ($list.Code -eq 0 -and $list.Text) { $runId = @($list.Text | ConvertFrom-Json | Where-Object { $_.headSha -eq $head } | Select-Object -First 1 -ExpandProperty databaseId) | Select-Object -First 1 }
        if ($runId) { break }
        if ([DateTime]::UtcNow -ge $deadline) { Stop-Release 1 "no release.yml run for $head within $FindRunSec s (gh run list: $($list.Text)) $repeat" }
        Start-Sleep -Seconds 5
    }
    Write-Output "do    watching the release.yml run $runId"
    $watch = Invoke-Gh run watch $runId --repo $GitHubRepo --exit-status --interval 30
    if ($watch.Code -ne 0) { Stop-Release 1 "the release.yml run $runId failed (gh run view $runId --log-failed): $(@($watch.Out) | Select-Object -Last 3) $repeat" }
    Write-Output "ok    the release.yml run $runId passed"
}

# One downloaded file of the release, the only one that matches $Pattern: its name, its .sha256, its build attestation.
function Test-ReleaseFile([string] $Pattern, [string] $Name) {
    $files = @(Get-ChildItem -LiteralPath $work -File | Where-Object { $_.Name -like $Pattern })
    $sums = @(Get-ChildItem -LiteralPath $work -File | Where-Object { $_.Name -like "$Pattern.sha256" })
    if ($files.Count -ne 1 -or $sums.Count -ne 1) { Stop-Release 1 "the release $tag must carry one $Name and its .sha256; it has $($files.Count) and $($sums.Count)" }
    $file = $files[0]
    if ($file.Name -cne $Name) { Stop-Release 1 "$tag carries $($file.Name), not $Name" }
    $want = ([IO.File]::ReadAllText($sums[0].FullName).Trim() -split '\s+')[0].ToLowerInvariant()
    $have = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($want -ne $have) { Stop-Release 1 "the hash of $Name is $have, its .sha256 says $want" }
    Write-Output "ok    $Name matches its .sha256 ($have)"

    $vouched = Invoke-Gh attestation verify $file.FullName --repo $GitHubRepo --signer-workflow "$GitHubRepo/.github/workflows/release.yml" --source-digest $head --source-ref "refs/tags/$tag" --deny-self-hosted-runners
    if ($vouched.Code -ne 0) { Stop-Release 1 "no valid build attestation of $Name by release.yml of $GitHubRepo for ${head}: $($vouched.Text)" }
    Write-Output "ok    the build attestation of $Name names $GitHubRepo, release.yml and $head"
}

# The release's zip ($zip is its file) and Setup.exe into $work, both proven to be the build of the tagged commit.
function Test-ReleaseDownload {
    # update.json is there after an earlier signing only: gh fails when no pattern matches, not when one does not.
    $got = Invoke-Gh release download $tag --repo $GitHubRepo --pattern '*.zip' --pattern '*.zip.sha256' --pattern '*-setup.exe' --pattern '*-setup.exe.sha256' --pattern update.json --dir $work
    if ($got.Code -ne 0) { Stop-Release 1 "gh release download $tag failed: $($got.Text) $repeat" }
    $zipName = "bluetti-watcher-$version-win-x64.zip"
    $setupName = "bluetti-watcher-$version-setup.exe"
    Test-ReleaseFile '*.zip' $zipName
    Test-ReleaseFile '*-setup.exe' $setupName
    $script:zip = Get-Item -LiteralPath (Join-Path $work $zipName)
    # The numbers, not the text beside them: Inno Setup pads that one.
    $v = (Get-Item -LiteralPath (Join-Path $work $setupName)).VersionInfo
    $said = "$($v.FileMajorPart).$($v.FileMinorPart).$($v.FileBuildPart).$($v.FilePrivatePart)"
    if ($said -cne "$version.0") { Stop-Release 1 "the file version of $setupName is $said, not $version" }
    Write-Output "ok    the file version of $setupName is $said"
}

# The unpacked release: the commit's own scripts, and an installer that runs.
function Test-ReleaseScripts {
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseSingularNouns', '', Justification = 'all of them')]
    param()
    $pkg = Join-Path $work 'pkg'
    # .NET refuses an entry that leads out of the folder.
    [IO.Compression.ZipFile]::ExtractToDirectory($zip.FullName, $pkg)
    $foreign = @(Get-ForeignReleaseFile $pkg $Repo $head)
    if ($foreign) { Stop-Release 1 "$($zip.Name) holds files that are not those of ${tag}: $($foreign -join ', '); nothing of it was run" }
    Write-Output "ok    the scripts of $($zip.Name) are those of $tag"
    $installer = Join-Path $pkg 'bin\BluettiWatcher.exe'
    if (-not (Test-Path -LiteralPath $installer)) { Stop-Release 1 "no bin\BluettiWatcher.exe in $($zip.Name)" }
    $PSNativeCommandUseErrorActionPreference = $false
    $dry = @(& $installer --install --dry-run 2>&1 | ForEach-Object { "$_" })
    $dryCode = $LASTEXITCODE
    $dry | ForEach-Object { Write-Output "      install: $_" }
    if ($dryCode -ne 0) { Stop-Release 1 "the release's bin\BluettiWatcher.exe --install --dry-run exited $dryCode" }
}

# update.json signed and uploaded, unless the release has the one this key signed for this zip.
function Add-ReleaseSignature {
    $manifest = Join-Path $work 'update.json'
    if ((Test-Path -LiteralPath $manifest) -and (Test-UpdateManifest $manifest $zip.FullName $version $key)) {
        Write-Output "ok    the release's update.json is signed with this key for this zip already: it stays"
        return
    }
    New-UpdateManifest -Zip $zip.FullName -Version $version -Out $manifest -Key $key
    $up = Invoke-Gh release upload $tag $manifest --clobber --repo $GitHubRepo
    if ($up.Code -ne 0) { Stop-Release 1 "the upload of update.json to $tag failed: $($up.Text) $repeat" }
    Write-Output "do    signed update.json ($keyName) and uploaded it to $tag"
}

$work = Join-Path ([IO.Path]::GetTempPath()) ("bluetti-watcher-release-$version-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
try {
    if ($Push) { Start-ReleaseRun }
    $script:tagged = $true
    $null = New-Item -ItemType Directory -Path $work
    Test-ReleaseDownload
    Test-ReleaseScripts
    Add-ReleaseSignature
    Write-Output "release: $tag is out, verified and signed (gh release view $tag)"
    exit 0
}
catch { Stop-Release $(if ($script:tagged) { 1 } else { 2 }) "$(if ($script:tagged) { "FAILED with $tag out: " } else { 'COULD NOT RUN: ' })$($_.Exception.Message)" }
finally { if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue } }
