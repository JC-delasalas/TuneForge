# Runs Windows' own file repair with a log: DISM /RestoreHealth, then SFC /scannow, then a re-check.
# Windows asks for permission (UAC). It can take 30 minutes or more; keep the PC plugged in and awake.
# The log is written as it goes: build\repair-log.txt

$root = Split-Path -Parent $PSScriptRoot
$cli = Join-Path $root 'build\bin\tfcli.exe'
$log = Join-Path $root 'build\repair-log.txt'
if (-not (Test-Path $cli)) { throw "Build first: .\build.ps1" }
Remove-Item $log -ErrorAction SilentlyContinue

try {
    $p = Start-Process $cli -ArgumentList 'repair', "`"$log`"" -Verb RunAs -PassThru -Wait
    "Repair finished with exit code $($p.ExitCode)."
} catch {
    "The repair did not start (administrator permission was not given): $($_.Exception.Message)"
}
if (Test-Path $log) { Get-Content $log -Encoding UTF8 } else { "No log was written." }
