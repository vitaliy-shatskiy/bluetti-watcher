<#
package.ps1 - fills the release folder around a published bin/ and zips it. PowerShell: release.yml runs it on the
runner, beside publish.ps1.

The zip holds what a user needs to run and set up the service: bin (no .pdb, .xml or logs; BluettiWatcher.exe and its
service twin BluettiWatcherService.exe, written here when the publish left none), install.ps1 and the tools it loads,
tools/update-run.ps1, which the service of an installed version starts to update itself, power-mode, the READMEs,
docs/configuration.md, CHANGELOG.md, LICENSE and THIRD-PARTY-NOTICES.md. Everything else the docs link to (design, API,
protocol, contributing, security, integrations, images, videos) stays on GitHub: such a link is rewritten to its page at
the release's tag.

  pwsh -NoProfile -File tools/package.ps1 -Pkg dist/pkg -Version 1.2.3 -Ref v1.2.3 -Repository owner/name

A zip over the limits of the updater (64 MB, 1,000 entries, 256 MB unpacked) is refused: no installed service would take it.
The folder -Pkg stays as it was packed: tools/build-setup.ps1 makes Setup.exe from it, of the same bytes.
Prints the zip's path on the last line. Exit: 0 packed · 1 a check failed · 2 did not run.
#>
param(
    [string] $Pkg,
    [string] $Version,
    [string] $Ref,
    [string] $Repository,
    [string] $Root = (Split-Path $PSScriptRoot -Parent)
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-StrictMode -Version 3.0

# Repo-relative files that go into the zip, beside bin/.
$tools = 'tools/swap.ps1', 'tools/wake-task.ps1', 'tools/broker-task.ps1', 'tools/shortcut.ps1', 'tools/update-run.ps1'
$required = 'install.ps1', 'README.md', 'LICENSE', 'THIRD-PARTY-NOTICES.md', 'docs/configuration.md'
$optional = 'README.uk.md', 'CHANGELOG.md', 'power-mode/README.md'

try {
    foreach ($name in 'Pkg', 'Version', 'Ref', 'Repository') {
        if ([string]::IsNullOrWhiteSpace((Get-Variable $name -ValueOnly))) { Write-Output "package: COULD NOT RUN: -$name is not set"; exit 2 }
    }
    $Pkg = [IO.Path]::GetFullPath($Pkg)
    if (-not (Test-Path -LiteralPath (Join-Path $Pkg 'bin/BluettiWatcher.exe'))) { Write-Output 'package: no BluettiWatcher.exe in the publish output'; exit 1 }
    Get-ChildItem (Join-Path $Pkg 'bin') -File -Recurse | Where-Object { $_.Extension -in '.log', '.pdb', '.xml' } | Remove-Item
    # The logon task starts the twin: the same exe but for the subsystem field, whatever made it.
    . (Join-Path $PSScriptRoot 'swap.ps1')
    $exe = Join-Path $Pkg 'bin/BluettiWatcher.exe'
    $twin = Join-Path $Pkg 'bin/BluettiWatcherService.exe'
    $null = New-WatcherServiceExe -Dir (Join-Path $Pkg 'bin')
    $want = [IO.File]::ReadAllBytes($exe)
    $at = [BitConverter]::ToInt32($want, 0x3C) + 24 + 68
    $want[$at] = 2
    $want[$at + 1] = 0
    if (-not [Linq.Enumerable]::SequenceEqual($want, [IO.File]::ReadAllBytes($twin))) { Write-Output 'package: BluettiWatcherService.exe is not the published BluettiWatcher.exe with the Windows GUI subsystem'; exit 1 }
    # The exe carries code ported from bluetti-bt-lib (MIT): no release without its notice.
    foreach ($f in $required + $tools) {
        if (-not (Test-Path -LiteralPath (Join-Path $Root $f))) { Write-Output "package: $f is missing: the release needs it"; exit 1 }
    }
    $files = @($required + $tools + ($optional | Where-Object { Test-Path -LiteralPath (Join-Path $Root $_) }))
    $files += Get-ChildItem (Join-Path $Root 'power-mode') -Filter '*.ps1' -File | ForEach-Object { "power-mode/$($_.Name)" }
    foreach ($f in $files) {
        $to = Join-Path $Pkg $f
        $null = New-Item -ItemType Directory -Force -Path (Split-Path $to -Parent)
        Copy-Item -LiteralPath (Join-Path $Root $f) -Destination $to
    }

    # A link to a file that is not in the zip points at GitHub, at this tag: a page for a document, the raw file for an image or video.
    $blob = "https://github.com/$Repository/blob/$Ref/"
    $raw = "https://raw.githubusercontent.com/$Repository/$Ref/"
    $script:unresolved = @()
    foreach ($f in $files | Where-Object { $_ -like '*.md' }) {
        $script:doc = $f
        $script:dir = (Split-Path $f -Parent) -replace '\\', '/'
        $file = Join-Path $Pkg $f
        $text = Get-Content -Raw -LiteralPath $file
        # One link target -> the same target, or its GitHub address when the file is not in the zip.
        $resolve = {
            param([string] $target)
            if ($target -match '^(https?:|mailto:|#|data:)') { return $target }
            $path = ($target -split '#', 2)[0]
            $anchor = if ($target.Contains('#')) { '#' + ($target -split '#', 2)[1] } else { '' }
            # The target as a repo-relative path: ".." steps resolved against the document's own folder.
            $parts = [Collections.Generic.List[string]]::new()
            foreach ($p in (@($script:dir, $path) -join '/') -split '/') {
                if ($p -eq '' -or $p -eq '.') { continue }
                # A step above the repository's root names no file of it.
                if ($p -eq '..') { if ($parts.Count -eq 0) { $script:unresolved += "$($script:doc): $target"; return $target }; $parts.RemoveAt($parts.Count - 1); continue }
                $parts.Add($p)
            }
            $repoPath = $parts -join '/'
            if (Test-Path -LiteralPath (Join-Path $Pkg $repoPath)) { return $target }
            if (-not (Test-Path -LiteralPath (Join-Path $Root $repoPath))) { $script:unresolved += "$($script:doc): $target"; return $target }
            $media = $repoPath -match '\.(png|jpe?g|gif|webp|svg|mp4|webm)$'
            $(if ($media) { $raw } else { $blob }) + $repoPath + $anchor
        }
        $text = [regex]::Replace($text, '(?<pre>\]\()(?<t>[^)\s]+)(?<post>\))', { param($m) $m.Groups['pre'].Value + (& $resolve $m.Groups['t'].Value) + $m.Groups['post'].Value })
        $text = [regex]::Replace($text, '(?<pre>(?:src|href|poster)=")(?<t>[^"\s]+)(?<post>")', { param($m) $m.Groups['pre'].Value + (& $resolve $m.Groups['t'].Value) + $m.Groups['post'].Value })
        # srcset: candidates separated by commas, each a target and an optional descriptor ("a.png 1x, b.png 2x").
        $text = [regex]::Replace($text, '(?<pre>srcset=")(?<set>[^"]+)(?<post>")', {
                param($m)
                $candidates = foreach ($c in $m.Groups['set'].Value -split ',') {
                    $bits = $c.Trim() -split '\s+', 2
                    if (-not $bits[0]) { continue }
                    (& $resolve $bits[0]) + $(if ($bits.Count -gt 1) { ' ' + $bits[1] } else { '' })
                }
                $m.Groups['pre'].Value + ($candidates -join ', ') + $m.Groups['post'].Value
            })
        [IO.File]::WriteAllText($file, $text)
    }
    if ($script:unresolved) { Write-Output 'package: links to files that do not exist in the repository:'; $script:unresolved | Write-Output; exit 1 }

    $bad = Get-ChildItem (Join-Path $Pkg 'bin') -File -Recurse | Where-Object { $_.Extension -in '.pdb', '.xml' }
    if ($bad) { Write-Output "package: debug or doc files left in bin: $($bad.Name -join ', ')"; exit 1 }
    $zip = Join-Path (Split-Path $Pkg -Parent) "bluetti-watcher-$Version-win-x64.zip"
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
    Compress-Archive -Path (Join-Path $Pkg '*') -DestinationPath $zip
    # What is in the zip, read back, and the limits of Update/ReleaseManifest.cs and Update/UpdatePackage.cs.
    $read = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $names = @($read.Entries.FullName) -replace '\\', '/'
        $unpacked = ($read.Entries | Measure-Object -Property Length -Sum).Sum
    }
    finally { $read.Dispose() }
    $gone = @(@('bin/BluettiWatcher.exe', 'bin/BluettiWatcherService.exe') + $files | Where-Object { $_ -notin $names })
    if ($gone) { Write-Output "package: not in the zip: $($gone -join ', ')"; exit 1 }
    $size = (Get-Item -LiteralPath $zip).Length
    Write-Output ("package: {0:N1} MB zipped, {1} entries, {2:N1} MB unpacked" -f ($size / 1MB), $names.Count, ($unpacked / 1MB))
    if ($size -gt 64MB -or $names.Count -gt 1000 -or $unpacked -gt 256MB) { Write-Output 'package: over the limits of the updater (64 MB, 1,000 entries, 256 MB unpacked): no installed service would take it'; exit 1 }
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$zip.sha256", "$hash  $(Split-Path $zip -Leaf)")
    Write-Output $zip
    exit 0
}
catch { Write-Output "package: COULD NOT RUN: $($_.Exception.Message) at line $($_.InvocationInfo.ScriptLineNumber)"; exit 2 }
