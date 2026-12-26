# Checks the interface against measurable accessibility rules (WCAG 2.2, level AA).
#   .\tools\ui-audit.ps1         text contrast of the theme's colours (build.ps1 runs this every time)
#   .\tools\ui-audit.ps1 -App    also walks every page of a running TuneForge (standard mode): each control must
#                                have a name, be reachable by keyboard and be at least 24 x 24 pixels
param([switch]$App)

$xaml = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\src\App\Theme.xaml'))
$c = @{}
foreach ($m in [regex]::Matches($xaml, 'SolidColorBrush x:Key="(\w+)" Color="#([0-9A-Fa-f]{6})"')) { $c[$m.Groups[1].Value] = $m.Groups[2].Value }
function Part($hex, $i) { [Convert]::ToInt32($hex.Substring($i, 2), 16) }
function Light($hex) {
    $v = foreach ($i in 0, 2, 4) { $x = (Part $hex $i) / 255; if ($x -le 0.03928) { $x / 12.92 } else { [Math]::Pow(($x + 0.055) / 1.055, 2.4) } }
    0.2126 * $v[0] + 0.7152 * $v[1] + 0.0722 * $v[2]
}
function Ratio($a, $b) { $x = Light $a; $y = Light $b; ([Math]::Max($x, $y) + 0.05) / ([Math]::Min($x, $y) + 0.05) }
function Mix($a, $b, $share) { -join (0, 2, 4 | ForEach-Object { '{0:X2}' -f [int]((Part $a $_) * (1 - $share) + (Part $b $_) * $share) }) }

$script:bad = 0; $script:pairs = 0; $script:lowest = 99
function Test-Pair($what, $front, $back, $least = 4.5) {
    $r = Ratio $front $back
    $script:pairs++; if ($r -lt $script:lowest) { $script:lowest = $r }
    if ($r -lt $least) { $script:bad++; 'LOW CONTRAST  {0}: {1:0.00} (needs {2})' -f $what, $r, $least }
}
foreach ($f in 'Text', 'TextDim', 'TextFaint', 'AccentText', 'Ok', 'Warn', 'Crit', 'Info') {
    foreach ($b in 'Bg0', 'Bg1', 'Card', 'CardAlt', 'Raised', 'AccentSoft') { Test-Pair "$f on $b" $c[$f] $c[$b] }
}
# White on the main button, along its whole gradient.
$g = [regex]::Match($xaml, '(?s)x:Key="ButtonGradient".*?Color="#(\w{6})".*?Color="#(\w{6})"')
foreach ($t in 0, 0.25, 0.5, 0.75, 1) { Test-Pair "white on the main button at $t" 'FFFFFF' (Mix $g.Groups[1].Value $g.Groups[2].Value $t) }
# Labels on a core tile that is filled (the fill is half transparent).
foreach ($a in 'Accent', 'Teal') { Test-Pair "core name on a $a tile" $c['Text'] (Mix $c['Bg0'] $c[$a] 0.5) }
'Contrast: {0} colour pairs, lowest {1:0.00}, {2} too low.' -f $script:pairs, $script:lowest, $script:bad

if ($App) {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    $A = [System.Windows.Automation.AutomationElement]; $T = [System.Windows.Automation.ControlType]
    $p = Get-Process TuneForge -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 -and $_.Path } | Select-Object -First 1
    if (-not $p) { 'TuneForge is not running.'; exit 1 }
    $win = $A::FromHandle($p.MainWindowHandle)
    function Find-Kind($type) { $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition ($A::ControlTypeProperty, $type))) }
    function Test-Page($page) {
        $n = 0
        foreach ($type in $T::Button, $T::RadioButton, $T::CheckBox, $T::Edit, $T::ComboBox) {
            foreach ($e in (Find-Kind $type)) {
                $i = $e.Current
                if ($i.AutomationId -match '^(PART_|Minimize|Maximize|Restore|Close)' -or $i.ClassName -eq 'RepeatButton' -or $i.BoundingRectangle.IsEmpty) { continue }
                $n++
                $who = '{0}: {1} "{2}" {3}' -f $page, $i.LocalizedControlType, $i.Name, $i.AutomationId
                if (-not $i.Name) { $script:bad++; "NO NAME       $who" }
                if ($i.IsEnabled -and -not $i.IsKeyboardFocusable) { $script:bad++; "NO KEYBOARD   $who" }
                $r = $i.BoundingRectangle
                if ($r.Height -lt 24 -or $r.Width -lt 24) { $script:bad++; 'SMALL TARGET  {0} ({1:0} x {2:0})' -f $who, $r.Width, $r.Height }
            }
        }
        '{0}: {1} controls checked' -f $page, $n
    }
    foreach ($page in 'Overview', 'Processor', 'Memory', 'Graphics', 'Motherboard', 'Storage', 'Display', 'Battery', 'Speed test') {
        & (Join-Path $PSScriptRoot 'ui-press.ps1') -Select $page | Out-Null; Start-Sleep -Milliseconds 900
        Test-Page $page
    }
    '{0} problems in all.' -f $script:bad
}
if ($script:bad -gt 0) { exit 1 } else { exit 0 }
