<#
update-sign.ps1 - the signature of a release's update.json and the check of its zip before it is signed. tools/release.ps1
dot-sources the functions (that changes nothing); started with -NewKey it makes a key pair.

  pwsh -NoProfile -File tools/update-sign.ps1 -NewKey

-NewKey prints the public key and puts the private one on the clipboard, out of Windows' clipboard history and cloud sync;
it is shown and saved nowhere. Store it, put the public key into src/BluettiWatcher/Update/UpdateKeys.cs, copy something
else. The spare pair is a second run, its private key stored in another place than the first. To check a stored key, run
tools/release.ps1 (a dry run) with it in BLUETTI_UPDATE_KEY: it names the constant the key belongs to.

update.json = { "signed": base64, "signature": base64 }: "signed" is the JSON { version, file, size, sha256, signedAt },
the signature ECDSA P-256 with SHA-256 over its bytes, in the IEEE P1363 format (.NET's default; DER is refused by the
service). A public key is a SubjectPublicKeyInfo, a private one a PKCS#8, both as base64.

Exit of -NewKey: 0 made · 2 could not run.
#>
[CmdletBinding()]
param([switch] $NewKey)

$script:UpdateHash = [Security.Cryptography.HashAlgorithmName]::SHA256

# The private key as an object: from BLUETTI_UPDATE_KEY, or from text the caller took out of it. The errors never quote it.
function Open-UpdateKey([string] $Text = $env:BLUETTI_UPDATE_KEY) {
    if ([string]::IsNullOrWhiteSpace($Text)) { throw 'BLUETTI_UPDATE_KEY is not set (the private key that signs update.json)' }
    $key = [Security.Cryptography.ECDsa]::Create()
    try {
        $read = 0
        $key.ImportPkcs8PrivateKey([Convert]::FromBase64String($Text.Trim()), [ref] $read)
    }
    catch { $key.Dispose(); throw 'BLUETTI_UPDATE_KEY holds no private key (PKCS#8 as base64)' }
    $key
}

function Get-UpdatePublicKey([Security.Cryptography.ECDsa] $Key) { [Convert]::ToBase64String($Key.ExportSubjectPublicKeyInfo()) }

# The constant of UpdateKeys.cs ('Current' or 'Spare') that is this key's public half; nothing = no installed exe would accept it.
function Get-UpdateKeyName([Security.Cryptography.ECDsa] $Key, [string] $KeysFile) {
    if (-not (Test-Path -LiteralPath $KeysFile)) { throw "no $KeysFile (the public keys the exe accepts)" }
    $public = Get-UpdatePublicKey $Key
    # From the line's start: a commented-out constant is none.
    $constants = [regex]::Matches([IO.File]::ReadAllText($KeysFile), '(?m)^[ \t]*(?:public|internal|private)[ \t]+const[ \t]+string[ \t]+(Current|Spare)\s*=\s*"([^"]+)"\s*;')
    foreach ($c in $constants) { if ($c.Groups[2].Value -ceq $public) { return $c.Groups[1].Value } }
}

function Get-UpdateSignedPart([string] $Zip, [string] $Version) {
    [ordered]@{
        version = $Version
        file    = Split-Path $Zip -Leaf
        size    = (Get-Item -LiteralPath $Zip).Length
        sha256  = (Get-FileHash -LiteralPath $Zip -Algorithm SHA256).Hash.ToLowerInvariant()
    }
}

# Writes update.json for the zip.
function New-UpdateManifest {
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string] $Zip,
        [Parameter(Mandatory)] [string] $Version,
        [Parameter(Mandatory)] [string] $Out,
        [DateTimeOffset] $SignedAt = [DateTimeOffset]::UtcNow,
        [Security.Cryptography.ECDsa] $Key = (Open-UpdateKey)
    )
    $part = Get-UpdateSignedPart $Zip $Version
    $part.signedAt = $SignedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", [cultureinfo]::InvariantCulture)
    $signed = [Text.Encoding]::UTF8.GetBytes(($part | ConvertTo-Json -Compress))
    $manifest = [ordered]@{
        signed    = [Convert]::ToBase64String($signed)
        signature = [Convert]::ToBase64String($Key.SignData($signed, $script:UpdateHash, [Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation))
    }
    if ($PSCmdlet.ShouldProcess($Out, 'write the signed manifest')) { [IO.File]::WriteAllText($Out, ($manifest | ConvertTo-Json) + "`n") }
}

# True when the file is signed with this key and names exactly this zip and version.
function Test-UpdateManifest([string] $Path, [string] $Zip, [string] $Version, [Security.Cryptography.ECDsa] $Key) {
    try {
        $manifest = [IO.File]::ReadAllText($Path) | ConvertFrom-Json
        $signed = [Convert]::FromBase64String($manifest.signed)
        if (-not $Key.VerifyData($signed, [Convert]::FromBase64String($manifest.signature), $script:UpdateHash)) { return $false }
        $said = [Text.Encoding]::UTF8.GetString($signed) | ConvertFrom-Json
    }
    catch { return $false }
    $part = Get-UpdateSignedPart $Zip $Version
    foreach ($name in $part.Keys) { if ("$($said.$name)" -cne "$($part[$name])") { return $false } }
    $true
}

# The unpacked files that are not the commit's own, relative with '/': each one but the documents (package.ps1 rewrites
# their links) and the built binaries (the attestation vouches for them). Git compares, as the runner's checkout may
# have written CRLF where the commit holds LF.
function Get-ForeignReleaseFile([string] $Pkg, [string] $Repo, [string] $Commit) {
    $PSNativeCommandUseErrorActionPreference = $false
    $tree = & git -C $Repo -c core.quotepath=off ls-tree -r $Commit
    if ($LASTEXITCODE) { throw "git ls-tree $Commit failed: $LASTEXITCODE" }
    $blobs = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::Ordinal)
    foreach ($line in $tree) { if ($line -match '^\d+ blob ([0-9a-f]+)\t(.+)$') { $blobs[$Matches[2]] = $Matches[1] } }
    foreach ($file in Get-ChildItem -LiteralPath $Pkg -Recurse -File -Force) {
        $name = [IO.Path]::GetRelativePath($Pkg, $file.FullName).Replace('\', '/')
        if ($name -like '*.md' -or $name -match '^bin/[^/]+\.(exe|dll)$') { continue }
        $blob = & git -C $Repo hash-object --path $name -- $file.FullName 2>$null
        if ($LASTEXITCODE) { throw "git hash-object $name failed: $LASTEXITCODE" }
        if (-not $blobs.ContainsKey($name) -or $blobs[$name] -cne $blob) { $name }
    }
}

# Text on the clipboard that Windows keeps out of its history and does not send to other devices
# (learn.microsoft.com, "Cloud Clipboard and Clipboard History Formats"). Set-Clipboard offers neither.
function Set-SecretClipboard {
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)] [string] $Text)
    Add-Type -AssemblyName System.Windows.Forms
    $data = [Windows.Forms.DataObject]::new()
    $data.SetText($Text)
    foreach ($format in 'ExcludeClipboardContentFromMonitorProcessing', 'CanIncludeInClipboardHistory', 'CanUploadToCloudClipboard') {
        $data.SetData($format, [IO.MemoryStream]::new([byte[]]::new(4)))
    }
    if (-not $PSCmdlet.ShouldProcess('the clipboard', 'put the private key')) { return }
    # $true: it stays when this process ends.
    [Windows.Forms.Clipboard]::SetDataObject($data, $true, 10, 100)
    if ([Windows.Forms.Clipboard]::GetText() -cne $Text) { throw 'the clipboard did not take the private key' }
}

# A new pair: the private half goes to $Copy only, the public one is returned.
function New-UpdateKeyPair {
    [CmdletBinding(SupportsShouldProcess)]
    param([scriptblock] $Copy = { param($text) Set-SecretClipboard -Text $text })
    $key = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
    try {
        if ($PSCmdlet.ShouldProcess('the clipboard', 'put a new private key')) { $null = & $Copy ([Convert]::ToBase64String($key.ExportPkcs8PrivateKey())) }
        Get-UpdatePublicKey $key
    }
    finally { $key.Dispose() }
}

if ($MyInvocation.InvocationName -eq '.') { return }
if (-not $NewKey) { Write-Output 'update-sign: COULD NOT RUN: -NewKey makes a key pair; the functions are for tools/release.ps1'; exit 2 }
$ErrorActionPreference = 'Stop'
try {
    $public = New-UpdateKeyPair
    Write-Output "public key (src/BluettiWatcher/Update/UpdateKeys.cs, Current or Spare): $public"
    Write-Output 'the private key is on the clipboard and nowhere else: store it now, then copy something else'
    exit 0
}
catch { Write-Output "update-sign: COULD NOT RUN: $($_.Exception.Message)"; exit 2 }
