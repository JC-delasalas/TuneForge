# Runs the administrator walkthrough once and shows its report.
# Windows will ask for permission (UAC), because the point is to exercise the features that need it.
#
# What it changes on the PC: it asks Windows for one restore point. Everything else is read-only
# or happens to throw-away files, folders and registry values that the test creates and removes:
#   - files under C:\Windows\Temp\tf-admintest-*
#   - one HKLM "Run" value pointing at a file that does not exist
#   - one exported driver package (inside the same temp folder)
#   - a test install into "C:\Program Files\TuneForge-WalkthroughTest", uninstalled again
#   - a short real boost: the Windows power mode is switched to Best performance and one service
#     (SysMain or Windows Search) is paused, then both are put back and checked
#   - one throw-away broken shortcut in the all-users Start menu, removed again, and a throw-away
#     folder in your profile (used to check that your own files are refused while elevated)
#   - a read-only check of drive C: (chkdsk /scan), which can take a few minutes
# It does not clean real files, install drivers, or run SFC / DISM repair.

param([string]$Only = '')   # optional: run only steps whose name contains one of these comma-separated words

$root = Split-Path -Parent $PSScriptRoot
$cli = Join-Path $root 'build\bin\tfcli.exe'
$setup = Join-Path $root 'dist\TuneForgeSetup.exe'
$report = Join-Path $root 'build\admin-report.txt'
if (-not (Test-Path $cli)) { throw "Build first: .\build.ps1" }
Remove-Item $report -ErrorAction SilentlyContinue

try {
    $argList = @('admintest', "`"$report`"", "`"$setup`"")
    if ($Only) { $argList += "`"$Only`"" }
    $p = Start-Process $cli -ArgumentList $argList -Verb RunAs -PassThru -Wait
    "Walkthrough finished with exit code $($p.ExitCode)."
} catch {
    "The walkthrough did not start (administrator permission was not given): $($_.Exception.Message)"
}
if (Test-Path $report) { Get-Content $report -Encoding UTF8 } else { "No report was written." }
