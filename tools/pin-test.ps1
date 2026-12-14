# Live test for Pin & fade with the default shortcuts: opens a test window, presses Ctrl+Win+Alt+P, scrolls down
# twice with Ctrl+Win+Alt held over it, checks it is topmost and faded, then unpins and closes it.
# Runs the given exe in place of the installed Knack and restarts the installed one afterwards.
param([string]$Exe = "$env:LOCALAPPDATA\Knack\Knack.exe", [string]$Shot = "")
$ErrorActionPreference = 'Stop'
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class P {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [StructLayout(LayoutKind.Sequential)] public struct PT { public int X, Y; }
  [DllImport("user32.dll")] public static extern IntPtr FindWindow(string c, string t);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(PT p);
  [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint f);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
  [DllImport("user32.dll")] public static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte a, out uint f);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int x, int y, int data, UIntPtr extra);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern bool GetCursorPos(out PT p);
  public static void Down(byte vk) { keybd_event(vk, 0, 0, UIntPtr.Zero); }
  public static void Up(byte vk) { keybd_event(vk, 0, 2, UIntPtr.Zero); }
}
'@
function Mods-Down { [P]::Down(0x11); [P]::Down(0x5B); [P]::Down(0x12) }
function Mods-Up { [P]::Up(0x12); [P]::Up(0x5B); [P]::Up(0x11) }
# Make the test window active, or stop: the shortcuts must never land on one of the user's real windows (e.g. a game).
function Focus-Test($h) {
  for ($i = 0; $i -lt 10; $i++) {
    [P]::Down(0x12); [P]::Up(0x12)   # an Alt tap lets a background process change the active window
    [void][P]::SetForegroundWindow($h)
    Start-Sleep -Milliseconds 150
    if ([P]::GetForegroundWindow() -eq $h) { return }
  }
  throw 'Could not make the test window active; stopping before pressing any shortcut.'
}
function Report($h, $label) {
  $ex = [P]::GetWindowLongPtr($h, -20).ToInt64()
  $key = 0; $a = 0; $f = 0
  $layered = [P]::GetLayeredWindowAttributes($h, [ref]$key, [ref]$a, [ref]$f)
  "{0}: topmost={1} alpha={2}" -f $label, [bool]($ex -band 8), $(if ($layered -and ($f -band 2)) { $a } else { 255 })
}

Get-Process Knack -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 800
$k = Start-Process $Exe -ArgumentList '--tray' -PassThru
$p = $null
[P+PT]$cursor = New-Object P+PT
[void][P]::GetCursorPos([ref]$cursor)
try {
  Start-Sleep -Seconds 3
  $p = Start-Process powershell -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSScriptRoot\test-window.ps1`"" -PassThru
  $h = [IntPtr]::Zero
  for ($i = 0; $i -lt 150 -and $h -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 200; $h = [P]::FindWindow([NullString]::Value, 'KnackTest') }
  Start-Sleep -Milliseconds 500
  Focus-Test $h
  Report $h 'before'

  Mods-Down; [P]::Down(0x50); [P]::Up(0x50); Mods-Up
  Start-Sleep -Milliseconds 400
  Report $h 'after pin'

  $r = New-Object P+RECT; [void][P]::GetWindowRect($h, [ref]$r)
  [void][P]::SetCursorPos([int](($r.L + $r.R) / 2), [int](($r.T + $r.B) / 2))
  Start-Sleep -Milliseconds 100
  $c = New-Object P+PT; $c.X = [int](($r.L + $r.R) / 2); $c.Y = [int](($r.T + $r.B) / 2)
  if ([P]::GetAncestor([P]::WindowFromPoint($c), 2) -ne $h) { throw 'Something else is over the test window; not scrolling.' }
  Mods-Down
  [P]::mouse_event(0x0800, 0, 0, -120, [UIntPtr]::Zero); Start-Sleep -Milliseconds 100
  [P]::mouse_event(0x0800, 0, 0, -120, [UIntPtr]::Zero); Start-Sleep -Milliseconds 100
  Mods-Up
  Start-Sleep -Milliseconds 300
  Report $h 'after 2 scrolls down'
  if ($Shot) {
    Add-Type -AssemblyName System.Drawing
    $bmp = New-Object System.Drawing.Bitmap ($r.R - $r.L), ($r.B - $r.T)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.L, $r.T, 0, 0, $bmp.Size)
    $bmp.Save($Shot); $g.Dispose(); $bmp.Dispose()
    "screenshot: $Shot"
  }

  Focus-Test $h
  Mods-Down; [P]::Down(0x50); [P]::Up(0x50); Mods-Up
  Start-Sleep -Milliseconds 400
  Report $h 'after unpin'
} finally {
  Mods-Up
  [void][P]::SetCursorPos($cursor.X, $cursor.Y)
  if ($p) { $p | Stop-Process -Force -ErrorAction SilentlyContinue }
  Stop-Process -Id $k.Id -Force -ErrorAction SilentlyContinue
  Start-Sleep -Milliseconds 800
  Start-Process "$env:LOCALAPPDATA\Knack\Knack.exe" -ArgumentList '--tray'
  'Installed Knack restarted in the tray.'
}
