<#
test-update-sign.ps1 - tools/update-sign.ps1 with throwaway keys in a temp folder: the signed manifest, the key against
UpdateKeys.cs, the zip's files against a commit, the new pair. Offline; the clipboard is a fake, nothing of the PC is read.

  pwsh -NoProfile -File tools/test-update-sign.ps1            -Verbose lists each case with its milliseconds

Exit: 0 every case passed · 1 a case failed · 2 did not run.
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$sign = Join-Path $PSScriptRoot 'update-sign.ps1'
if (-not (Test-Path -LiteralPath $sign)) { Write-Output "test-update-sign: COULD NOT RUN: no $sign"; exit 2 }
if (-not (Get-Command git -ErrorAction SilentlyContinue)) { Write-Output 'test-update-sign: COULD NOT RUN: git is not on PATH'; exit 2 }
try {
    . $sign
    $base = Join-Path ([IO.Path]::GetTempPath()) ('bluetti-watcher-sign-test-' + [Guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $base
}
catch { Write-Output "test-update-sign: COULD NOT RUN: $($_.Exception.Message)"; exit 2 }

$script:failed = 0
$script:passed = 0
$clock = [Diagnostics.Stopwatch]::StartNew()
function Check([string] $name, [bool] $ok, [string] $detail = '') {
    if ($ok) { $script:passed++ } else { $script:failed++; Write-Output "FAIL  $name $detail" }
    Write-Verbose "$($clock.ElapsedMilliseconds) ms  $name"
    $clock.Restart()
}
function Get-ErrorText([scriptblock] $run) { try { $null = & $run; '' } catch { $_.Exception.Message } }
function Invoke-TestGit { $at, $rest = $args; $said = & git -C $at -c user.name=test -c user.email=test@example.invalid @rest 2>&1; if ($LASTEXITCODE) { throw "git $rest failed in ${at}: $($said -join ' ')" } }

$savedKey = $env:BLUETTI_UPDATE_KEY
try {
    # ---- the pair
    $copied = [Collections.Generic.List[string]]::new()
    $said = @(New-UpdateKeyPair -Copy { param($text) $copied.Add($text) })
    $private = $copied[0]
    $key = Open-UpdateKey $private
    Check 'a new pair: only the public half is returned, the private one goes to the clipboard' ($copied.Count -eq 1 -and $said.Count -eq 1 -and $said[0] -ceq (Get-UpdatePublicKey $key))
    Check 'the pair is on P-256' ($key.ExportParameters($false).Curve.Oid.Value -eq '1.2.840.10045.3.1.7')
    $null = New-UpdateKeyPair -Copy { param($text) $copied.Add($text) }
    $spare = Open-UpdateKey $copied[1]
    Check 'a second run makes another pair (the spare)' ($copied[1] -cne $private)

    # ---- the key text
    Check 'no key: refused by the name of its variable' ((Get-ErrorText { Open-UpdateKey ' ' }) -match 'BLUETTI_UPDATE_KEY is not set')
    $broken = $private.Substring(0, 60)
    $text = Get-ErrorText { Open-UpdateKey $broken }
    Check 'a broken key: refused, its text not quoted' ($text -match 'holds no private key' -and -not $text.Contains($broken.Substring(0, 20))) $text
    Check 'a public key in place of the private one: refused' ((Get-ErrorText { Open-UpdateKey $said[0] }) -match 'holds no private key')

    # ---- the constants of the exe
    $keys = Join-Path $base 'UpdateKeys.cs'
    $other = Get-UpdatePublicKey ([Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256))
    [IO.File]::WriteAllText($keys, "internal static class UpdateKeys`n{`n    public const string Current = `"$(Get-UpdatePublicKey $key)`";`n    internal const string Spare =`n        `"$(Get-UpdatePublicKey $spare)`";`n}`n")
    Check 'the key of Current is named' ((Get-UpdateKeyName $key $keys) -ceq 'Current')
    Check 'the key of Spare is named, its value on the next line' ((Get-UpdateKeyName $spare $keys) -ceq 'Spare')
    [IO.File]::WriteAllText($keys, "    // public const string Current = `"$(Get-UpdatePublicKey $key)`";`n    public const string Current = `"$other`";`n    public const string Old = `"$(Get-UpdatePublicKey $key)`";`n")
    Check 'a commented-out constant and one of another name do not count' ($null -eq (Get-UpdateKeyName $key $keys))
    Check 'no UpdateKeys.cs: an error, not "unknown key"' ((Get-ErrorText { Get-UpdateKeyName $key (Join-Path $base 'none.cs') }) -match 'none\.cs')

    # ---- the manifest
    $zip = Join-Path $base 'bluetti-watcher-9.8.7-win-x64.zip'
    [IO.File]::WriteAllText($zip, 'abc')
    $out = Join-Path $base 'update.json'
    $env:BLUETTI_UPDATE_KEY = $private
    New-UpdateManifest -Zip $zip -Version 9.8.7 -Out $out -SignedAt ([DateTimeOffset]::new(2026, 2, 3, 1, 30, 0, [TimeSpan]::FromHours(2)))
    $manifest = [IO.File]::ReadAllText($out) | ConvertFrom-Json -AsHashtable
    $bytes = [Convert]::FromBase64String($manifest.signed)
    $signature = [Convert]::FromBase64String($manifest.signature)
    # The hash is the SHA-256 test vector of "abc" (FIPS 180).
    $want = '{"version":"9.8.7","file":"bluetti-watcher-9.8.7-win-x64.zip","size":3,"sha256":"ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad","signedAt":"2026-02-02T23:30:00Z"}'
    Check 'update.json holds "signed" and "signature" only' ((($manifest.Keys | Sort-Object) -join ',') -ceq 'signature,signed')
    Check 'signed: version, plain file name, size, hash and the date in UTC' ([Text.Encoding]::UTF8.GetString($bytes) -ceq $want) ([Text.Encoding]::UTF8.GetString($bytes))
    $reader = [Security.Cryptography.ECDsa]::Create()
    $read = 0
    $reader.ImportSubjectPublicKeyInfo([Convert]::FromBase64String($said[0]), [ref] $read)
    Check 'the signature is 64 bytes P1363 and passes with the public key alone' ($signature.Length -eq 64 -and $reader.VerifyData($bytes, $signature, [Security.Cryptography.HashAlgorithmName]::SHA256))

    Check 'the manifest of this zip, version and key is recognised' (Test-UpdateManifest $out $zip 9.8.7 $key)
    Check 'not for another key' (-not (Test-UpdateManifest $out $zip 9.8.7 $spare))
    Check 'not for another version' (-not (Test-UpdateManifest $out $zip 9.8.8 $key))
    [IO.File]::WriteAllText($zip, 'abd')
    Check 'not for a zip of the same size with other bytes' (-not (Test-UpdateManifest $out $zip 9.8.7 $key))
    [IO.File]::WriteAllText($out, '<html>')
    Check 'not for a file that is no manifest' (-not (Test-UpdateManifest $out $zip 9.8.7 $key))

    # ---- the zip's files against the commit: real git, whose line-end rules are the point
    $repo = Join-Path $base 'repo'
    $pkg = Join-Path $base 'pkg'
    $null = New-Item -ItemType Directory -Path "$repo\tools", "$pkg\tools", "$pkg\bin"
    Invoke-TestGit $repo init --quiet
    [IO.File]::WriteAllText("$repo\.gitattributes", "* text=auto`n")
    [IO.File]::WriteAllText("$repo\install.ps1", "one`ntwo`n")
    [IO.File]::WriteAllText("$repo\tools\swap.ps1", "swap`n")
    [IO.File]::WriteAllText("$repo\README.md", "[a](b.md)`n")
    Invoke-TestGit $repo add install.ps1 tools/swap.ps1 README.md .gitattributes
    Invoke-TestGit $repo commit --quiet -m first
    $commit = (& git -C $repo rev-parse HEAD).Trim()
    [IO.File]::WriteAllText("$pkg\install.ps1", "one`r`ntwo`r`n")
    [IO.File]::WriteAllText("$pkg\tools\swap.ps1", "swap`n")
    [IO.File]::WriteAllText("$pkg\README.md", "[a](https://example.invalid/b.md)`n")
    [IO.File]::WriteAllBytes("$pkg\bin\BluettiWatcher.exe", [byte[]](1..9))
    $foreign = @(Get-ForeignReleaseFile $pkg $repo $commit)
    Check 'the commit''s files, CRLF for LF, a rewritten .md and the exe: nothing foreign' ($foreign.Count -eq 0) ($foreign -join ', ')
    # The checkout edited after the tag does not vouch for the zip: the commit does.
    [IO.File]::WriteAllText("$repo\tools\swap.ps1", "swap evil`n")
    [IO.File]::WriteAllText("$pkg\tools\swap.ps1", "swap evil`n")
    [IO.File]::WriteAllText("$pkg\tools\extra.ps1", "extra`n")
    [IO.File]::WriteAllText("$pkg\bin\run.ps1", "run`n")
    $foreign = @(Get-ForeignReleaseFile $pkg $repo $commit | Sort-Object)
    Check 'a changed script, an added one and one in bin are foreign' (($foreign -join ',') -ceq 'bin/run.ps1,tools/extra.ps1,tools/swap.ps1') ($foreign -join ', ')
    Check 'an unknown commit is an error, not "nothing foreign"' ((Get-ErrorText { Get-ForeignReleaseFile $pkg $repo ('0' * 40) 2>$null }) -match 'git ls-tree')

    # ---- the entry
    $line = @(& pwsh -NoProfile -NonInteractive -File $sign 2>&1 | ForEach-Object { "$_" })
    Check 'started without -NewKey: exit 2' ($LASTEXITCODE -eq 2 -and "$line" -match 'COULD NOT RUN') "$line"
}
catch {
    Write-Output "FAIL  unexpected: $($_.Exception.Message) at $($_.InvocationInfo.ScriptLineNumber)"
    $script:failed++
}
finally {
    # An empty string is not "not set": the variable is removed when it was not there.
    if ($null -eq $savedKey) { Remove-Item -LiteralPath env:BLUETTI_UPDATE_KEY -ErrorAction SilentlyContinue } else { $env:BLUETTI_UPDATE_KEY = $savedKey }
    Remove-Item -LiteralPath $base -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Output "test-update-sign: $script:passed passed, $script:failed failed"
if ($script:failed -gt 0) { exit 1 }
if ($script:passed -eq 0) { exit 2 }
exit 0
