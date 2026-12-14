# Live test for App homes: gives "powershell" a home in zone 1 of the main screen, opens a test window,
# and checks Knack moved it there. Restores settings.json afterwards. Run with the exe to test as -Exe.
param([string]$Exe = "$env:LOCALAPPDATA\Knack\Knack.exe")
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class W {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int s);
}
'@
$settings = Join-Path $env:APPDATA 'Knack\settings.json'
$backup = "$settings.homes-test-backup"
Copy-Item $settings $backup -Force

Get-Process Knack -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 800

$primary = [System.Windows.Forms.Screen]::PrimaryScreen
$json = Get-Content $settings -Raw | ConvertFrom-Json
$rule = [pscustomobject]@{ App = 'powershell'; Name = 'Test'; Screen = $primary.DeviceName; ScreenIndex = 1; Zone = 0; ZoneTo = 0 }
$json | Add-Member -NotePropertyName AppHomes -NotePropertyValue @($rule) -Force
$json | Add-Member -NotePropertyName AppHomesEnabled -NotePropertyValue $true -Force
[IO.File]::WriteAllText($settings, ($json | ConvertTo-Json -Depth 20))

$k = Start-Process $Exe -ArgumentList '--tray' -PassThru
try {
Start-Sleep -Seconds 3

$p = Start-Process powershell -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSScriptRoot\test-window.ps1`"" -PassThru
$h = [IntPtr]::Zero
for ($i = 0; $i -lt 150 -and $h -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 200; $p.Refresh(); $h = $p.MainWindowHandle }
Start-Sleep -Milliseconds 1500
$r = New-Object W+RECT
[void][W]::DwmGetWindowAttribute($h, 9, [ref]$r, 16)
$wa = $primary.WorkingArea
"Work area: $($wa.Left),$($wa.Top) $($wa.Width)x$($wa.Height)"
"Test window frame: $($r.L),$($r.T) -> $($r.R),$($r.B)  ($($r.R - $r.L)x$($r.B - $r.T))"
$p | Stop-Process -Force
} finally {
Stop-Process -Id $k.Id -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 800
Move-Item $backup $settings -Force
Start-Process "$env:LOCALAPPDATA\Knack\Knack.exe" -ArgumentList '--tray'
"Settings restored; Knack restarted in the tray."
}
