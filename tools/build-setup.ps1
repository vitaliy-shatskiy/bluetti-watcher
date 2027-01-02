<#
build-setup.ps1 - compiles installer/setup.iss around a filled release folder (publish.ps1, then package.ps1).
PowerShell: release.yml runs it on the runner, beside package.ps1.

  pwsh -NoProfile -File tools/build-setup.ps1 -Pkg dist/pkg -Version 1.2.3 -Out dist

Writes bluetti-watcher-<version>-setup.exe and its .sha256 to -Out. Needs Inno Setup 6.7: ISCC.exe on PATH, in its
usual folder, or named by -Iscc. -Define "Name=value;Name=value" passes more defines to the script (tests only).

Prints the exe's path on the last line. Exit: 0 made · 1 failed · 2 did not run.
#>
param(
    [string] $Pkg,
    [string] $Version,
    [string] $Out,
    [string] $Iscc,
    [string] $Define
)
$ErrorActionPreference = 'Stop'
# The compiler's exit code is read below.
$PSNativeCommandUseErrorActionPreference = $false
Set-StrictMode -Version 3.0

try {
    if ($args.Count) { Write-Output "build-setup: COULD NOT RUN: unknown argument $($args -join ' ')"; exit 2 }
    foreach ($name in 'Pkg', 'Version', 'Out') {
        if ([string]::IsNullOrWhiteSpace((Get-Variable $name -ValueOnly))) { Write-Output "build-setup: COULD NOT RUN: -$name is not set"; exit 2 }
    }
    if ($Version -notmatch '^\d+\.\d+\.\d+$') { Write-Output "build-setup: COULD NOT RUN: -Version must be X.Y.Z (it is '$Version')"; exit 2 }
    $Pkg = [IO.Path]::GetFullPath($Pkg, $PWD.ProviderPath)
    $Out = [IO.Path]::GetFullPath($Out, $PWD.ProviderPath)
    if (-not $Iscc) {
        $onPath = Get-Command ISCC.exe -CommandType Application -ErrorAction Ignore | Select-Object -First 1
        $places = @(
            if ($onPath) { $onPath.Source }
            "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
            "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
            "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
        )
        $Iscc = $places | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    }
    if (-not $Iscc -or -not (Test-Path -LiteralPath $Iscc)) { Write-Output 'build-setup: COULD NOT RUN: no ISCC.exe; install Inno Setup 6.7 or name it with -Iscc'; exit 2 }

    if (-not (Test-Path -LiteralPath (Join-Path $Pkg 'bin/BluettiWatcher.exe'))) { Write-Output "build-setup: no bin\BluettiWatcher.exe in $Pkg"; exit 1 }
    $base = "bluetti-watcher-$Version-setup"
    $exe = Join-Path $Out "$base.exe"
    foreach ($old in $exe, "$exe.sha256") { if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old } }

    $defines = @("/DPkg=$Pkg", "/DVersion=$Version") + @($Define -split ';' | Where-Object { $_ } | ForEach-Object { "/D$_" })
    $log = & $Iscc /Qp "/O$Out" "/F$base" @defines (Join-Path (Split-Path $PSScriptRoot -Parent) 'installer/setup.iss') 2>&1
    $code = $LASTEXITCODE
    # A warning is a mistake in the script: no release carries one.
    $warnings = @($log | Where-Object { "$_" -match '^\s*Warning:' })
    if ($code -ne 0 -or $warnings) {
        $log | Select-Object -Last 15 | ForEach-Object { "$_" }
        if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
        Write-Output "build-setup: the compiler failed (exit $code, $($warnings.Count) warnings)"
        exit 1
    }
    $hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$exe.sha256", "$hash  $base.exe")
    Write-Output $exe
    exit 0
}
catch { Write-Output "build-setup: COULD NOT RUN: $($_.Exception.Message) at line $($_.InvocationInfo.ScriptLineNumber)"; exit 2 }
