# Development helper for manual UI testing: brings the running TuneForge window to the front at a fixed
# position and saves a picture of just that window (works even when other windows overlap it).
#   .\tools\ui-capture.ps1 [-Out build\shots\live.png] [-NoActivate]
#   -Release     stop keeping the window above others
#   -Background  show the window without bringing it forward, underneath everything else, and capture it
#                there (for testing while someone is using the PC)
param([string]$Out = '', [switch]$NoActivate, [int]$Width = 1280, [int]$Height = 800, [switch]$Release, [switch]$Background)

Add-Type -AssemblyName System.Drawing
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class UiCap {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool r);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
  [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
  [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
  [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
}
"@
$root = Split-Path -Parent $PSScriptRoot
if (-not $Out) { $Out = Join-Path $root 'build\shots\live.png' }
$p = Get-Process TuneForge -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 -and $_.Path } | Select-Object -First 1
if (-not $p) { "TuneForge is not running."; return }
$h = $p.MainWindowHandle
if ($Release) { [UiCap]::SetWindowPos($h, [IntPtr](-2), 0, 0, 0, 0, 0x13) | Out-Null; "window is no longer kept on top"; return }
if ($Background) {
    [UiCap]::ShowWindow($h, 4) | Out-Null                                            # show, do not activate
    [UiCap]::SetWindowPos($h, [IntPtr]1, 40, 20, $Width, $Height, 0x10) | Out-Null   # bottom of the stack, do not activate
    Start-Sleep -Milliseconds 600
}
elseif (-not $NoActivate) {
    [UiCap]::SetWindowPos($h, [IntPtr](-1), 0, 0, 0, 0, 0x13) | Out-Null   # keep above always-on-top widgets while testing
    [UiCap]::ShowWindow($h, 9) | Out-Null
    [UiCap]::MoveWindow($h, 40, 20, $Width, $Height, $true) | Out-Null
    (New-Object -ComObject WScript.Shell).AppActivate($p.Id) | Out-Null
    Start-Sleep -Milliseconds 350
}
$r = New-Object UiCap+RECT
[UiCap]::GetWindowRect($h, [ref]$r) | Out-Null
$w = $r.R - $r.L; $ht = $r.B - $r.T
$scale = [Math]::Max(1.0, [UiCap]::GetDpiForWindow($h) / 96.0)   # the window draws at the display's scaling
$bmp = New-Object System.Drawing.Bitmap ([int]($w * $scale)), ([int]($ht * $scale))
$g = [System.Drawing.Graphics]::FromImage($bmp)
$dc = $g.GetHdc()
[UiCap]::PrintWindow($h, $dc, 2) | Out-Null   # 2 = render the full content, including hardware-drawn parts
$g.ReleaseHdc($dc); $g.Dispose()
New-Item -ItemType Directory -Force (Split-Path -Parent $Out) | Out-Null
# Save at the window's logical size, so a point in the picture is the same point in the window.
$small = New-Object System.Drawing.Bitmap $w, $ht
$g2 = [System.Drawing.Graphics]::FromImage($small); $g2.InterpolationMode = 'HighQualityBicubic'; $g2.DrawImage($bmp, 0, 0, $w, $ht); $g2.Dispose()
$small.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png); $small.Dispose(); $bmp.Dispose()
# Is the window really on top at a few points (so a click there reaches it)?
$onTop = 0; $checked = 0
foreach ($fx in 0.1, 0.5, 0.9) { foreach ($fy in 0.15, 0.5, 0.9) {
    $pt = New-Object UiCap+POINT; $pt.X = [int]($r.L + $w * $fx); $pt.Y = [int]($r.T + $ht * $fy)
    $checked++; if ([UiCap]::GetAncestor([UiCap]::WindowFromPoint($pt), 2) -eq $h) { $onTop++ }
} }
"window at ($($r.L),$($r.T)) size ${w}x${ht}; foreground: $([UiCap]::GetForegroundWindow() -eq $h); on top at $onTop of $checked sample points; saved $Out"
