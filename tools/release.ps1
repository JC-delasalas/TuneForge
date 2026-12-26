# Makes a new version of TuneForge, ready to publish, in dist\release.
#
#   1. Write what changed in CHANGELOG.md under "## 1.2.0".
#   2. .\tools\release.ps1 -Version 1.2.0
#
# It sets the version number, builds, runs every test, signs the installer's description (update.json)
# and then reads the result back the way an installed copy will. Nothing is uploaded. When the update
# address is a folder on this PC, the release is copied there, which publishes it.
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$KeyFile = (Join-Path $env:USERPROFILE '.tuneforge\update-signing.key')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Add-Type -AssemblyName System.Core, System.Security
$utf8 = New-Object Text.UTF8Encoding $false

# ---- everything that can be wrong, before anything is changed
if ($Version -notmatch '^\d{1,4}\.\d{1,4}\.\d{1,4}$') { throw 'The version must look like 1.2.0.' }
$versionFile = Join-Path $root 'src\Version.cs'
$oldText = [IO.File]::ReadAllText($versionFile)
$old = [regex]::Match($oldText, 'Number = "([\d.]+)"').Groups[1].Value
if ([version]$Version -lt [version]$old) { throw "Version $Version is older than the current $old. Installed copies only accept newer versions." }

$source = [IO.File]::ReadAllText((Join-Path $root 'src\Core\UpdateSource.cs'))
$address = [regex]::Match($source, 'string Address = @?"([^"]*)"').Groups[1].Value
$public = [regex]::Match($source, 'string PublicKey = "([^"]*)"').Groups[1].Value
if (-not $address -or -not $public) { throw 'Updates are not set up yet. Run tools\set-up-updates.ps1 first.' }
if (-not (Test-Path $KeyFile)) { throw "The signing key is not at $KeyFile." }
$rsa = New-Object System.Security.Cryptography.RSACng
$rsa.FromXmlString([Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($KeyFile), $null, 'CurrentUser')))
if ($rsa.ToXmlString($false) -ne $public) { throw 'The signing key does not belong to the public key in the source. Installed copies would refuse this release.' }

$section = [regex]::Match([IO.File]::ReadAllText((Join-Path $root 'CHANGELOG.md')), ('(?ms)^## ' + [regex]::Escape($Version) + '[ \t]*\r?$(.*?)(?=^## |\z)'))
$notes = @([regex]::Matches($section.Groups[1].Value, '(?m)^- (.+?)\s*$') | ForEach-Object { $_.Groups[1].Value })
if ($notes.Count -eq 0) { throw "CHANGELOG.md has no list under '## $Version'. Write what changed first." }

# ---- build and test
[IO.File]::WriteAllText($versionFile, $oldText.Replace("Number = `"$old`"", "Number = `"$Version`""), $utf8)
$done = $false
try {
    & (Join-Path $root 'build.ps1')

    $out = Join-Path $root 'dist\release'
    New-Item -ItemType Directory -Force $out | Out-Null
    Get-ChildItem $out -File | Where-Object { $_.Name -like 'TuneForgeSetup*.exe' -or $_.Name -eq 'update.json' } | Remove-Item -Force
    $name = "TuneForgeSetup-$Version.exe"
    $setup = Join-Path $out $name
    Copy-Item (Join-Path $root 'dist\TuneForgeSetup.exe') $setup

    # ---- describe and sign
    $manifest = $utf8.GetBytes((ConvertTo-Json ([ordered]@{
        product  = 'TuneForge'
        version  = $Version
        released = (Get-Date -Format 'yyyy-MM-dd')
        file     = $name
        size     = (Get-Item $setup).Length
        sha256   = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
        notes    = $notes
    })))
    $signature = $rsa.SignData($manifest, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pss)
    $json = ConvertTo-Json ([ordered]@{ manifest = [Convert]::ToBase64String($manifest); signature = [Convert]::ToBase64String($signature) })
    [IO.File]::WriteAllText((Join-Path $out 'update.json'), $json, $utf8)

    & (Join-Path $root 'build\bin\tfcli.exe') verify-release $out
    if ($LASTEXITCODE -ne 0) { throw 'The finished release did not pass its own check.' }
    $done = $true
}
finally { if (-not $done) { [IO.File]::WriteAllText($versionFile, $oldText, $utf8) } }

# ---- publish or say how
if ($address -match '^[A-Za-z]:\\') {
    New-Item -ItemType Directory -Force $address | Out-Null
    Copy-Item $setup $address -Force                               # the installer first: update.json must never name a missing file
    Copy-Item (Join-Path $out 'update.json') $address -Force
    Write-Host "Published to $address" -ForegroundColor Green
}
else {
    Write-Host "Not published yet. Upload both files in $out to a new release, marked as the latest:" -ForegroundColor Yellow
    Write-Host "  $name"
    Write-Host '  update.json'
}
Write-Host "Then commit and tag it: git commit -am `"Version $Version`"; git tag v$Version"
