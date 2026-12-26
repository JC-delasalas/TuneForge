# Sets up updates, once: makes the signing key and writes where updates come from into the source.
#
#   .\tools\set-up-updates.ps1 -Address https://github.com/<name>/<repository>/releases/latest/download
#   .\tools\set-up-updates.ps1 -Address D:\TuneForge-releases        (a folder on this PC)
#
# The private key is encrypted for your Windows account and kept outside the repository. Whoever has it
# can make updates that every installed copy accepts, so never share it. If it is lost, run this again:
# installed copies then refuse new updates until you install one version by hand.
param(
    [Parameter(Mandatory = $true)][string]$Address,
    [string]$KeyFile = (Join-Path $env:USERPROFILE '.tuneforge\update-signing.key')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Add-Type -AssemblyName System.Core, System.Security

$Address = $Address.TrimEnd('/', '\')
if ($Address -notmatch '^https://[^\s"\\]+$' -and $Address -notmatch '^[A-Za-z]:\\[^"]+$') {
    throw 'The address must start with https:// or be a folder on this PC such as D:\Releases.'
}
if ([IO.Path]::GetFullPath($KeyFile).StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Keep the private key outside the repository, so it can never be published by accident.'
}

$rsa = New-Object System.Security.Cryptography.RSACng 3072
if (Test-Path $KeyFile) {
    $plain = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($KeyFile), $null, 'CurrentUser')
    $rsa.FromXmlString([Text.Encoding]::UTF8.GetString($plain))
    Write-Host "Using the existing key: $KeyFile"
}
else {
    New-Item -ItemType Directory -Force (Split-Path -Parent $KeyFile) | Out-Null
    $plain = [Text.Encoding]::UTF8.GetBytes($rsa.ToXmlString($true))
    [IO.File]::WriteAllBytes($KeyFile, [Security.Cryptography.ProtectedData]::Protect($plain, $null, 'CurrentUser'))
    Write-Host "New signing key: $KeyFile" -ForegroundColor Green
}

$source = Join-Path $root 'src\Core\UpdateSource.cs'
$text = [IO.File]::ReadAllText($source)
$text = [regex]::Replace($text, '(string Address = )@?"[^"]*"', { param($m) $m.Groups[1].Value + '@"' + $Address + '"' })
$text = [regex]::Replace($text, '(string PublicKey = )"[^"]*"', { param($m) $m.Groups[1].Value + '"' + $rsa.ToXmlString($false) + '"' })
[IO.File]::WriteAllText($source, $text, (New-Object Text.UTF8Encoding $false))
Write-Host "Updates will come from $Address" -ForegroundColor Green
Write-Host 'Next: tools\release.ps1 -Version <number>'
