<#
update-run.ps1 - for an installed 2.2.0, whose update button starts exactly
  pwsh -NoProfile -NonInteractive -File <release>\tools\update-run.ps1 -Register
and reads the exit code, then update\result.json. All the work is the exe's (src/BluettiWatcher/Update/UpdateSupervisor.cs);
later versions start the exe themselves. It stays in the release while a 2.2.0 may be installed somewhere.

  -Register   BluettiWatcher.exe --update-register: registers and starts the temporary task
  (nothing)   BluettiWatcher.exe --update-run: what that task runs

Exit: the exe's: 0 done · 1 refused, or the next run goes on · 2 could not run.
#>
[CmdletBinding()]
param([switch] $Register)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false   # the exit code is the answer
try {
    & (Join-Path (Split-Path -Parent $PSScriptRoot) 'bin\BluettiWatcher.exe') $(if ($Register) { '--update-register' } else { '--update-run' })
    exit $LASTEXITCODE
}
catch { Write-Output "update-run: COULD NOT RUN: $($_.Exception.Message)"; exit 2 }
