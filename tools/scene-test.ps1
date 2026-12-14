# Live test for Scenes, without touching the user's own windows or pressing any keys:
#  1. builds a tiny throwaway app (KnackSceneTest.exe) and a scene that puts it in zone 3 of the main screen,
#  2. runs the scene with `Knack.exe --scene` (Knack must start the app and snap it),
#  3. moves the app away and runs the scene again (Knack must move it back),
#  4. checks the Store-app launch id Knack works out for Paint against Windows' own list (nothing is opened).
# Settings are backed up and restored; the installed Knack is restarted afterwards.
param([string]$Exe = "$env:LOCALAPPDATA\Knack\Knack.exe")
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class S {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int s);
  [DllImport("user32.dll")] public static extern IntPtr FindWindow(string c, string t);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
}
'@
function Frame($h) { $r = New-Object S+RECT; [void][S]::DwmGetWindowAttribute($h, 9, [ref]$r, 16); "$($r.L),$($r.T) $($r.R - $r.L)x$($r.B - $r.T)" }
function Wait-Window { $h = [IntPtr]::Zero; for ($i = 0; $i -lt 75 -and $h -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 200; $h = [S]::FindWindow([NullString]::Value, 'KnackSceneTest') }; $h }

$work = Join-Path $env:TEMP 'knack-scene-test'
New-Item -ItemType Directory -Force $work | Out-Null
$testExe = Join-Path $work 'KnackSceneTest.exe'
if (-not (Test-Path $testExe)) {
  Add-Type -OutputAssembly $testExe -OutputType WindowsApplication -ReferencedAssemblies System.Windows.Forms -TypeDefinition @'
public static class Program {
  [System.STAThread] public static void Main() {
    var f = new System.Windows.Forms.Form { Text = "KnackSceneTest", Width = 600, Height = 400, StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen };
    System.Windows.Forms.Application.Run(f);
  }
}
'@
}

$settings = Join-Path $env:APPDATA 'Knack\settings.json'
$backup = "$settings.scene-test-backup"
Copy-Item $settings $backup -Force
Get-Process Knack -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 800

$primary = [System.Windows.Forms.Screen]::PrimaryScreen
$json = Get-Content $settings -Raw | ConvertFrom-Json
$item = [pscustomobject]@{ App = 'KnackSceneTest'; Name = 'Scene test'; Screen = $primary.DeviceName; ScreenIndex = 1; Zone = 2; ZoneTo = 2; ExePath = $testExe }
$scene = [pscustomobject]@{ Id = 'test0001'; Name = 'KnackTest'; Apps = @($item) }
$json | Add-Member -NotePropertyName Scenes -NotePropertyValue @($scene) -Force
[IO.File]::WriteAllText($settings, ($json | ConvertTo-Json -Depth 20))

$k = Start-Process $Exe -ArgumentList '--tray' -PassThru
try {
  Start-Sleep -Seconds 3
  Start-Process $Exe -ArgumentList '--scene', 'KnackTest'
  $h = Wait-Window
  if ($h -eq [IntPtr]::Zero) { throw 'The scene did not start the test app.' }
  Start-Sleep -Milliseconds 1500
  "started by scene: $(Frame $h)"

  [void][S]::SetWindowPos($h, [IntPtr]::Zero, 200, 200, 500, 300, 0x14)
  Start-Sleep -Milliseconds 300
  "moved away: $(Frame $h)"
  Start-Process $Exe -ArgumentList '--scene', 'KnackTest'
  Start-Sleep -Milliseconds 2000
  "after running the scene again: $(Frame $h)"

  $paint = Get-AppxPackage Microsoft.Paint
  if ($paint) {
    $out = Join-Path $work 'aumid.txt'
    Start-Process $Exe -ArgumentList '--test-aumid', "`"$($paint.InstallLocation)\PaintApp\mspaint.exe`"", "`"$out`"" -Wait
    "Knack's id for Paint: $(Get-Content $out)"
    "Windows' id for Paint: $((Get-StartApps | Where-Object Name -eq 'Paint').AppID)"
  }
} finally {
  Get-Process KnackSceneTest -ErrorAction SilentlyContinue | Stop-Process -Force
  Stop-Process -Id $k.Id -Force -ErrorAction SilentlyContinue
  Start-Sleep -Milliseconds 800
  Move-Item $backup $settings -Force
  Start-Process "$env:LOCALAPPDATA\Knack\Knack.exe" -ArgumentList '--tray'
  'Settings restored; installed Knack restarted in the tray.'
}
