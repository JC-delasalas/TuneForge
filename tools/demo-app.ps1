# Creates (or removes) a harmless fake "installed app" for testing the Uninstaller end to end
# without touching a real program. Everything it makes is listed below and removed by -Remove.
#
#   .\tools\demo-app.ps1            create "TuneForge Demo App"
#   .\tools\demo-app.ps1 -Remove    remove whatever is left of it
#
# What it creates:
#   - a folder with two small files:  C:\ProgramData\TfDemoVendor\TuneForge Demo App
#   - an Add/Remove Programs entry for the current user (HKCU ...\Uninstall\TfDemoApp)
#   - a settings key:                 HKCU\Software\TfDemoVendor\TuneForge Demo App
# Its "uninstaller" is Windows' own reg.exe deleting the Add/Remove entry, so the folder and the
# settings key are left behind exactly like a sloppy real uninstaller would leave them.
param([switch]$Remove)

$dir = Join-Path $env:ProgramData 'TfDemoVendor\TuneForge Demo App'
$unKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\TfDemoApp'
$appKey = 'HKCU:\Software\TfDemoVendor'

if ($Remove) {
    Remove-Item (Join-Path $env:ProgramData 'TfDemoVendor') -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item $unKey -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item $appKey -Recurse -Force -ErrorAction SilentlyContinue
    "Demo app removed. Folder left: $(Test-Path $dir); entry left: $(Test-Path $unKey); settings key left: $(Test-Path $appKey)"
    return
}

New-Item -ItemType Directory -Force $dir | Out-Null
Set-Content (Join-Path $dir 'settings.ini') "[demo]`nvalue=1"
Set-Content (Join-Path $dir 'readme.txt') 'Leftover file from the TuneForge demo app.'
New-Item "$appKey\TuneForge Demo App" -Force | Out-Null
Set-ItemProperty "$appKey\TuneForge Demo App" -Name 'Installed' -Value 1
New-Item $unKey -Force | Out-Null
$reg = Join-Path $env:WINDIR 'System32\reg.exe'
Set-ItemProperty $unKey -Name 'DisplayName' -Value 'TuneForge Demo App'
Set-ItemProperty $unKey -Name 'Publisher' -Value 'TfDemoVendor'
Set-ItemProperty $unKey -Name 'DisplayVersion' -Value '1.0'
Set-ItemProperty $unKey -Name 'InstallLocation' -Value $dir
Set-ItemProperty $unKey -Name 'UninstallString' -Value "`"$reg`" delete `"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\TfDemoApp`" /f"
"Demo app created: folder $(Test-Path $dir), entry $(Test-Path $unKey), settings key $(Test-Path "$appKey\TuneForge Demo App")"
