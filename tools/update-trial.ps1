<#
update-trial.ps1 - a real update by the page's button on a developer's PC, before a release: two trial builds of this
checkout, the lower one installed for real, the higher one signed with a throwaway key and served from 127.0.0.1.

  pwsh -NoProfile -File tools/update-trial.ps1            both builds, packed and signed; nothing is installed
  pwsh -NoProfile -File tools/update-trial.ps1 -Apply     then (elevated shell) installs the lower one over the installed
                                                          service and its admin broker, serves the higher one and waits
                                                          until the button brought it in. The offer comes 5 minutes after
                                                          the service's start: it settles first
  ... -Apply -Broker                                      also waits for the button that updates the admin broker

A trial build trusts the throwaway key only and asks 127.0.0.1 only (BluettiWatcher.csproj, UpdateTestFeed). The key lives in
this process and goes with it. The PC runs a trial build afterwards: install a release over it. The data directory's
update-state.json is put back as it was, or removed when there was none, or the trial's version would hide lower releases.

Exit: 0 updated (without -Apply: built) · 1 a build, the installation or the update failed, or nobody pressed in time ·
2 could not run.
#>
[CmdletBinding()]
param(
    [switch] $Apply,
    [switch] $Broker,
    [string] $From = '2.3.0',
    [string] $To = '2.3.1',
    [string] $Work = (Join-Path ([IO.Path]::GetTempPath()) 'bluetti-watcher-trial'),
    [ValidateRange(1024, 65535)][int] $FeedPort = 18999,
    [ValidateRange(1, 65535)][int] $Port = 18940,
    [ValidateRange(1, 240)][int] $WaitMin = 30
)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -lt 7) { Write-Output 'update-trial: COULD NOT RUN: needs PowerShell 7 (pwsh)'; exit 2 }
$repo = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'update-sign.ps1')
if ([version] $To -le [version] $From) { Write-Output "update-trial: COULD NOT RUN: $To is not higher than $From"; exit 2 }
$admin = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if ($Apply -and -not $admin) { Write-Output 'update-trial: COULD NOT RUN: -Apply needs an elevated shell (the admin broker is installed too)'; exit 2 }
$feed = "http://127.0.0.1:$FeedPort"
$state = Join-Path $env:LOCALAPPDATA 'bluetti-watcher\update-state.json'

# One trial build, packed as a release -> the zip's path.
$build = {
    param($Repo, $Dir, $Version, $Feed, $Key)
    $ErrorActionPreference = 'Stop'
    Set-Location -LiteralPath $Repo   # global.json picks the SDK by the current folder
    if (Test-Path -LiteralPath $Dir) { Remove-Item -LiteralPath $Dir -Recurse -Force }
    $pkg = Join-Path $Dir 'pkg'
    # Its own intermediate folder: the trial's constants never lie in the checkout's obj.
    $said = & dotnet publish (Join-Path $Repo 'src\BluettiWatcher\BluettiWatcher.csproj') -c Release -r win-x64 -o (Join-Path $pkg 'bin') --artifacts-path (Join-Path $Dir 'build') -nologo `
        "-p:Version=$Version" "-p:UpdateTestFeed=$Feed" "-p:UpdateTestKey=$Key" -p:RestoreLockedMode=true 2>&1
    if ($LASTEXITCODE) { throw "the build of $Version failed:`n$(($said | Select-Object -Last 15) -join "`n")" }
    $said = & pwsh -NoProfile -NonInteractive -File (Join-Path $Repo 'tools\package.ps1') -Pkg $pkg -Version $Version -Ref "v$Version" -Repository 'vitaliy-shatskiy/bluetti-watcher' 2>&1
    if ($LASTEXITCODE) { throw "the package of $Version failed:`n$($said -join "`n")" }
    "$(@($said)[-1])"
}

# Answers one request of the trial build, as GitHub's two addresses would.
function Send-TrialFile([Net.HttpListenerContext] $Context, [hashtable] $Files) {
    $path = $Context.Request.Url.AbsolutePath
    $response = $Context.Response
    try {
        if ($Files.ContainsKey($path)) {
            $bytes = [IO.File]::ReadAllBytes($Files[$path])
            $response.ContentLength64 = $bytes.Length
            $response.OutputStream.Write($bytes, 0, $bytes.Length)
        }
        else { $response.StatusCode = 404 }
        Write-Output "feed: $path $($response.StatusCode)"
    }
    catch { Write-Output "feed: $path broke off: $($_.Exception.Message)" }
    finally { $response.Close() }
}

function Get-TrialAnswer([string] $Route) {
    try { Invoke-RestMethod -Uri "http://127.0.0.1:$Port$Route" -TimeoutSec 3 } catch { $null }   # the service is away while it is replaced
}

$key = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
$listener = $null
try {
    # The ILCompiler finds the MSVC linker through vswhere.exe on PATH (tools/publish.ps1).
    $env:PATH = "$(Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer');$env:PATH"
    $public = Get-UpdatePublicKey $key
    $jobs = @($From, $To | ForEach-Object { Start-ThreadJob -Name $_ -ScriptBlock $build -ArgumentList $repo, (Join-Path $Work $_), $_, $feed, $public })
    try { $zips = @($jobs | ForEach-Object { Receive-Job -Job $_ -Wait }) }
    catch { Write-Output "update-trial: $($_.Exception.Message)"; exit 1 }
    $zip = $zips[1]
    $manifest = Join-Path $Work 'update.json'
    New-UpdateManifest -Zip $zip -Version $To -Out $manifest -Key $key
    if (-not (Test-UpdateManifest $manifest $zip $To $key)) { Write-Output 'update-trial: the signed update.json does not verify'; exit 1 }
    Write-Output "update-trial: built $($zips -join ' and '), $To signed with a throwaway key"
    if (-not $Apply) { Write-Output 'dry run: nothing was installed. Run with -Apply in an elevated shell.'; exit 0 }

    $kept = if (Test-Path -LiteralPath $state) { [IO.File]::ReadAllText($state) }
    $listener = [Net.HttpListener]::new()
    $listener.Prefixes.Add("$feed/")
    $listener.Start()
    if ($null -ne $kept) { Remove-Item -LiteralPath $state -Force }
    # By the exe: an earlier trial left the higher version, and install.ps1 never goes back.
    & (Join-Path $Work "$From\pkg\bin\BluettiWatcher.exe") --install --port $Port --allow-downgrade
    if ($LASTEXITCODE) { Write-Output "update-trial: --install of $From ended with exit code $LASTEXITCODE"; exit 1 }
    & pwsh -NoProfile -NonInteractive -File (Join-Path $Work "$From\pkg\install.ps1") -Broker -Apply
    if ($LASTEXITCODE) { Write-Output "update-trial: the admin broker of $From was not installed, exit code $LASTEXITCODE"; exit 1 }

    Write-Output "update-trial: $From runs. Press the update button on http://127.0.0.1:$Port/, in Settings, once $To is offered (in about 5 minutes)"
    $files = @{ '/releases/latest/download/update.json' = $manifest; "/releases/download/v$To/$(Split-Path $zip -Leaf)" = $zip }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $next = $listener.GetContextAsync()
    $last = ''
    while ($clock.Elapsed.TotalMinutes -lt $WaitMin) {
        if ($next.Wait(2000)) { Send-TrialFile $next.Result $files; $next = $listener.GetContextAsync(); continue }
        $health = Get-TrialAnswer '/api/health'
        $update = Get-TrialAnswer '/api/update'
        if (-not $health -or -not $update) { continue }
        $now = "version $($health.version), update $($update.state) $($update.problem.code), broker $($update.broker.state) $($update.broker.version) $($update.broker.problem.code)"
        if ($now -cne $last) { Write-Output "$([DateTime]::Now.ToString('HH:mm:ss', [cultureinfo]::InvariantCulture)) $now"; $last = $now }
        if ($update.state -ceq 'failed') { Write-Output "update-trial: the update failed: $($update.problem.text)"; exit 1 }
        $done = "$($health.version)".StartsWith("$To.") -and $update.state -ceq 'current' -and -not (Get-ScheduledTask -TaskName 'BluettiWatcherUpdate' -ErrorAction SilentlyContinue)
        if ($done -and (-not $Broker -or $update.broker.version -ceq $To)) { Write-Output "updated: $From -> $To$(if ($Broker) { ', the admin broker too' })"; exit 0 }
    }
    Write-Output "update-trial: not updated within $WaitMin minutes: $last"
    exit 1
}
catch { Write-Output "update-trial: COULD NOT RUN: $($_.Exception.Message)"; exit 2 }
finally {
    if ($listener -and $listener.IsListening) {
        $listener.Close()
        if ($null -ne $kept) { [IO.File]::WriteAllText($state, $kept) } elseif (Test-Path -LiteralPath $state) { Remove-Item -LiteralPath $state -Force }
    }
    $key.Dispose()
}
