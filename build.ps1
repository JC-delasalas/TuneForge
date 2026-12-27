# Builds TuneForge with the compiler and MSBuild that ship inside Windows (.NET Framework 4.8).
# Nothing is downloaded. Output: build\bin (app) and dist\TuneForgeSetup.exe (installer).
#
#   .\build.ps1            build everything and run the engine self-tests
#   .\build.ps1 -SkipTests build only
#   .\build.ps1 -BinDir build\bin-test   build the app into another folder, for when a running copy of
#                                        TuneForge has build\bin in use (the installer still goes to dist\)
param([switch]$SkipTests, [string]$BinDir = 'build\bin')

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$msbuild = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe'
if (-not (Test-Path $msbuild)) { throw "MSBuild not found at $msbuild (.NET Framework 4.8 is required)." }

function Build-Project([string]$project, [string[]]$extra = @()) {
    Write-Host "Building $project ..." -ForegroundColor Cyan
    # MSB3644 / MSB3270: reference assemblies are resolved from the GAC because no targeting pack is installed. Harmless.
    & $msbuild (Join-Path $root $project) /nologo /v:m /clp:NoSummary /p:Configuration=Release @extra |
        Where-Object { $_ -notmatch 'MSB3644|MSB3270' } | ForEach-Object { Write-Host "  $_" }
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $project" }
}

$bin = Join-Path $root $BinDir
$binArgs = @()
if ($BinDir -ne 'build\bin') { $binArgs = @("/p:OutputPath=$bin\") }

# 1. Engine + command-line tool (also provides the icon generator).
Build-Project 'src\Cli\Cli.csproj' $binArgs

# 2. App icon, drawn in code so there is no binary asset to trust.
$ico = Join-Path $root 'src\App\Assets\app.ico'
& (Join-Path $bin 'tfcli.exe') makeicon $ico | Out-Null
if (-not (Test-Path $ico)) { throw 'Icon generation failed.' }

# 3. The app.
Build-Project 'src\App\App.csproj' $binArgs

# 4. Self-tests (sandboxed; they never touch real data).
if (-not $SkipTests) {
    & (Join-Path $root 'tools\ui-audit.ps1') | ForEach-Object { Write-Host "  $_" }
    if ($LASTEXITCODE -ne 0) { throw 'Some text in the theme is too hard to read. See tools\ui-audit.ps1.' }
    Write-Host 'Running engine self-tests ...' -ForegroundColor Cyan
    $results = @(& (Join-Path $bin 'tfcli.exe') selftest)
    $failed = $LASTEXITCODE -ne 0
    $results | Where-Object { $_ -match '^  FAIL ' } | ForEach-Object { Write-Host $_ -ForegroundColor Red }
    $results | Select-Object -Last 1 | ForEach-Object { Write-Host "  $_" }
    if ($failed) { throw 'Self-tests failed. Run build\bin\tfcli.exe selftest for details.' }
}

# 5. Installer: zip the app files and embed them in TuneForgeSetup.exe.
$setupProject = Join-Path $root 'src\Setup\Setup.csproj'
if (Test-Path $setupProject) {
    $payloadDir = Join-Path $root 'build\payload'
    $payloadZip = Join-Path $root 'build\payload.zip'
    Remove-Item $payloadDir -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item $payloadZip -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force $payloadDir | Out-Null
    foreach ($f in 'TuneForge.exe', 'TuneForge.Core.dll', 'tfcli.exe') { Copy-Item (Join-Path $bin $f) $payloadDir }
    Copy-Item (Join-Path $root 'docs\research-and-design.md') (Join-Path $payloadDir 'About TuneForge.md')
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($payloadDir, $payloadZip)

    Build-Project 'src\Setup\Setup.csproj'
    $dist = Join-Path $root 'dist'
    New-Item -ItemType Directory -Force $dist | Out-Null
    Copy-Item (Join-Path $root 'build\setup\TuneForgeSetup.exe') $dist -Force
    $setup = Get-Item (Join-Path $dist 'TuneForgeSetup.exe')
    Write-Host ("Installer: {0} ({1:N0} KB)" -f $setup.FullName, ($setup.Length / 1KB)) -ForegroundColor Green
}
Write-Host 'Done.' -ForegroundColor Green
