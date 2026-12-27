# Development helper for manual UI testing: operates the running TuneForge window through Windows'
# accessibility interface (the same one screen readers use), so no mouse or keyboard is taken over.
# Works only while TuneForge runs in standard mode; Windows does not let a standard process operate
# an administrator window.
#
#   .\tools\ui-press.ps1 -Press  BoostButton           press a button (by its name in the XAML, or its label)
#   .\tools\ui-press.ps1 -Toggle "Google Chrome"       flip a tick box or switch (by name or label)
#   .\tools\ui-press.ps1 -Select "High performance" -Near "game.exe"   choose a chip in the row that mentions the text
#   .\tools\ui-press.ps1 -Nav    "Boost"               open a page from the sidebar
#   .\tools\ui-press.ps1 -SetText PathBox -Value "C:\x"  put text in a box (by its name in the XAML)
#   .\tools\ui-press.ps1 -Texts  [-Match regex]        list the text on screen
param([string]$Press, [string]$Toggle, [string]$Select, [string]$Near, [string]$Nav, [string]$SetText, [string]$Value = '', [int]$Scroll = -1, [int]$Id = 0, [switch]$Texts, [string]$Match = '.')   # -Scroll 0..100: scroll the page (0 = top, 100 = bottom); -Id 1234: that process, when several run

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$A = [System.Windows.Automation.AutomationElement]
$T = [System.Windows.Automation.ControlType]
$p = Get-Process TuneForge -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 -and $_.Path -and ($Id -eq 0 -or $_.Id -eq $Id) } | Select-Object -First 1
if (-not $p) { 'TuneForge is not running.'; return }
$win = $A::FromHandle($p.MainWindowHandle)

function Find-All($type) {
    $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition ($A::ControlTypeProperty, $type)))
}
function Find-One($type, $key) {
    foreach ($e in (Find-All $type)) { if ($e.Current.AutomationId -eq $key -or $e.Current.Name -eq $key) { return $e } }
    return $null
}
function Middle-Y($element) {
    $r = $element.Current.BoundingRectangle
    return $r.Top + $r.Height / 2
}
# Rows are not separate elements in the accessibility tree, so "the chip in the row that mentions X" is
# found by position: the candidate whose vertical middle is closest to the text's, within one row height.
function Closest-To-Text($candidates, $text) {
    $label = $null
    foreach ($t in (Find-All $T::Text)) { if ($t.Current.Name -like "*$text*") { $label = $t; break } }
    if (-not $label) { return $null }
    $y = Middle-Y $label
    $best = $null; $bestGap = 30
    foreach ($c in $candidates) { $gap = [Math]::Abs((Middle-Y $c) - $y); if ($gap -lt $bestGap) { $best = $c; $bestGap = $gap } }
    return $best
}

if ($SetText) {
    $box = Find-One $T::Edit $SetText
    if (-not $box) { "No text box '$SetText'."; return }
    $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($Value)
    "typed into: $SetText"
}
if ($Press) {
    if ($Near) { $named = @(); foreach ($x in (Find-All $T::Button)) { if ($x.Current.Name -eq $Press) { $named += $x } }; $b = Closest-To-Text $named $Near }
    else { $b = Find-One $T::Button $Press }
    if (-not $b) { "No button '$Press'."; return }
    if (-not $b.Current.IsEnabled) { "Button '$Press' is disabled."; return }
    $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    "pressed: $Press"
}
if ($Toggle) {
    $c = Find-One $T::CheckBox $Toggle
    if (-not $c) { "No tick box or switch '$Toggle'."; return }
    $tp = $c.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    $tp.Toggle()
    Start-Sleep -Milliseconds 250
    "toggled: $Toggle -> $($tp.Current.ToggleState)"
}
if ($Select) {
    $named = @(); foreach ($r in (Find-All $T::RadioButton)) { if ($r.Current.Name -eq $Select) { $named += $r } }
    $hit = if ($Near) { Closest-To-Text $named $Near } elseif ($named.Count -eq 1) { $named[0] } else { $null }
    if (-not $hit) { "No single choice '$Select'" + $(if ($Near) { " in the row of '$Near'" } else { " ($($named.Count) found; use -Near)" }) + '.'; return }
    $hit.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    "selected: $Select" + $(if ($Near) { " (row: $Near)" })
}
if ($Nav) {
    foreach ($i in (Find-All $T::ListItem)) {
        $label = $i.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition ($A::NameProperty, $Nav)))
        if ($label) { $i.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); "opened: $Nav"; return }
    }
    "No page '$Nav'."
}
if ($Scroll -ge 0) {
    $done = $false
    foreach ($e in $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition ($A::IsScrollPatternAvailableProperty, $true)))) {
        $sp = $e.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
        if ($sp.Current.VerticallyScrollable -and $e.Current.ControlType -eq $T::Pane) { $sp.SetScrollPercent(-1, $Scroll); $done = $true; "scrolled to $Scroll%"; break }
    }
    if (-not $done) { 'Nothing to scroll.' }
}
if ($Texts) {
    foreach ($t in (Find-All $T::Text)) { $n = $t.Current.Name; if ($n -and $n -match $Match -and -not $t.Current.IsOffscreen) { $n } }
}
