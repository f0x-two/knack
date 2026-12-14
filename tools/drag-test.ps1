# End-to-end check of window zones: opens a test window, drags it by its title bar with Shift held, takes a screenshot
# mid-drag (the zones overlay should show), drops it, and prints where the window ended up.
# Usage: drag-test.ps1 -X 0.12 -Y 0.5 [-Ctrl] [-Shot C:\path\mid.png]   (X/Y = drop point as a fraction of the main screen)
param([double]$X = 0.12, [double]$Y = 0.5, [switch]$Ctrl, [string]$Shot = "$env:TEMP\knack-drag.png")

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class T {
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int x, int y, uint d, IntPtr e);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint f, IntPtr e);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int s);
  public static RECT Frame(IntPtr h) { RECT r; DwmGetWindowAttribute(h, 9, out r, 16); return r; }
}
"@
[void][T]::SetProcessDpiAwarenessContext([IntPtr]-4)

$p = Start-Process powershell -PassThru -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
  "`"$(Join-Path $PSScriptRoot 'test-window.ps1')`""
$h = [IntPtr]::Zero
for ($i = 0; $i -lt 150 -and $h -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 200; $h = [T]::FindWindow([NullString]::Value, "KnackTest") }
if ($h -ne [IntPtr]::Zero) { [void][T]::ShowWindow($h, 1) }
if ($h -eq [IntPtr]::Zero) { throw "test window did not open" }
Start-Sleep -Milliseconds 600
[void][T]::SetForegroundWindow($h)
$f0 = [T]::Frame($h)
"start frame: $($f0.L),$($f0.T) $($f0.R - $f0.L)x$($f0.B - $f0.T)"

$scr = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$tx = [int]($scr.Left + $X * $scr.Width); $ty = [int]($scr.Top + $Y * $scr.Height)
$sx = [int](($f0.L + $f0.R) / 2); $sy = $f0.T + 14

[void][T]::SetCursorPos($sx, $sy); Start-Sleep -Milliseconds 150
[T]::mouse_event(0x2, 0, 0, 0, [IntPtr]::Zero)          # left down
Start-Sleep -Milliseconds 150
for ($i = 1; $i -le 10; $i++) { [void][T]::SetCursorPos($sx + ($tx - $sx) * $i / 20, $sy + ($ty - $sy) * $i / 20); Start-Sleep -Milliseconds 25 }
[T]::keybd_event(0x10, 0, 0, [IntPtr]::Zero)             # Shift down
if ($Ctrl) { [T]::keybd_event(0x11, 0, 0, [IntPtr]::Zero) }
for ($i = 11; $i -le 20; $i++) { [void][T]::SetCursorPos($sx + ($tx - $sx) * $i / 20, $sy + ($ty - $sy) * $i / 20); Start-Sleep -Milliseconds 25 }
if ($Ctrl) {
  # stretch one zone to the right
  $tx2 = [int]($tx + $scr.Width * 0.3)
  for ($i = 1; $i -le 10; $i++) { [void][T]::SetCursorPos($tx + ($tx2 - $tx) * $i / 10, $ty); Start-Sleep -Milliseconds 25 }
}
Start-Sleep -Milliseconds 300
$vs = [System.Windows.Forms.SystemInformation]::VirtualScreen
$bmp = New-Object System.Drawing.Bitmap $vs.Width, $vs.Height
$g = [System.Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($vs.Left, $vs.Top, 0, 0, $bmp.Size); $g.Dispose()
$bmp.Save($Shot, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
[T]::mouse_event(0x4, 0, 0, 0, [IntPtr]::Zero)          # left up
if ($Ctrl) { [T]::keybd_event(0x11, 0, 2, [IntPtr]::Zero) }
[T]::keybd_event(0x10, 0, 2, [IntPtr]::Zero)             # Shift up
Start-Sleep -Milliseconds 500
$f1 = [T]::Frame($h)
"screen: $($scr.Left),$($scr.Top) $($scr.Width)x$($scr.Height)  drop at $tx,$ty"
"end frame:   $($f1.L),$($f1.T) $($f1.R - $f1.L)x$($f1.B - $f1.T)"
"screenshot: $Shot"
Stop-Process -Id $p.Id -ErrorAction SilentlyContinue
