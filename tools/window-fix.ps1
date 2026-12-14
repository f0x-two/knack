# Reads (and with -Reset, clears) Knack's pin on one window: always-on-top + DWM border colour.
param([long]$Hwnd, [switch]$Reset)
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class WF {
  [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int s);
  [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
}
'@
$h = [IntPtr]$Hwnd
$c = 0
$hr = [WF]::DwmGetWindowAttribute($h, 34, [ref]$c, 4)
"border colour read: hr=0x{0:X8} value=0x{1:X8}" -f $hr, $c
if ($Reset) {
  $d = -1
  "set border default: hr=0x{0:X8}" -f [WF]::DwmSetWindowAttribute($h, 34, [ref]$d, 4)
  "not topmost: " + [WF]::SetWindowPos($h, [IntPtr](-2), 0, 0, 0, 0, 0x13)
}
