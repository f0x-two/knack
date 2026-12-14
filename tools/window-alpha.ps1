# Shows (and with -Reset, restores to fully opaque) a window's layered alpha.
param([long]$Hwnd, [switch]$Reset)
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class WA {
  [DllImport("user32.dll")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
  [DllImport("user32.dll")] public static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
  [DllImport("user32.dll")] public static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte a, out uint f);
  [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte a, uint f);
}
'@
$h = [IntPtr]$Hwnd
$ex = [WA]::GetWindowLongPtr($h, -20).ToInt64()
$k = 0; $a = 0; $f = 0
$ok = [WA]::GetLayeredWindowAttributes($h, [ref]$k, [ref]$a, [ref]$f)
"layered={0} attrs={1} alpha={2} flags={3}" -f [bool]($ex -band 0x80000), $ok, $a, $f
if ($Reset -and ($ex -band 0x80000)) {
  [void][WA]::SetLayeredWindowAttributes($h, 0, 255, 2)
  [void][WA]::SetWindowLongPtr($h, -20, [IntPtr]($ex -band (-bnot 0x80000)))
  "restored"
}
