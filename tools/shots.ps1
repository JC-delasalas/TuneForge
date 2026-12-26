# Development helper: launches the app once per page and lets it save a picture of itself.
# Usage: .\tools\shots.ps1 [-Pages dashboard,cleaner]
param([string[]]$Pages = @('dashboard','boost','cleaner','health','startup','apps','drivers','updates','tools','hardware','processor'))

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'build\bin\TuneForge.exe'
$out = Join-Path $root 'build\shots'
New-Item -ItemType Directory -Force $out | Out-Null

# Seconds each page needs before its data has loaded.
$delay = @{ boost = 9; dashboard = 40; cleaner = 45; health = 30; startup = 10; apps = 8; drivers = 80; updates = 30; tools = 6; large = 30; settings = 5; hardware = 9; processor = 9; memory = 9; graphics = 9; board = 9; storage = 9; display = 9; battery = 9; speed = 9 }

$procs = @()
foreach ($page in $Pages) {
    $png = Join-Path $out "$page.png"
    Remove-Item $png -ErrorAction SilentlyContinue
    $procs += Start-Process $exe -ArgumentList '--page', $page, '--shot', "`"$png`"", '--delay', $delay[$page] -PassThru
}
foreach ($p in $procs) {
    if (-not $p.WaitForExit(150000)) { $p.Kill(); "timed out: $($p.Id)" }
}
Get-ChildItem $out -Filter *.png | Select-Object Name, Length
