# Test for the Scenes "close other apps" option, without closing any of the user's own windows:
#  opens two throwaway apps, KnackSceneTest (in the scene) and KnackCloseTest (not in it), then runs
#  `Knack.exe --test-close`, which lists every app the scene WOULD close but only really closes KnackCloseTest.
# Pass: KnackCloseTest closed, KnackSceneTest still open, neither the scene app nor a Never-close app is listed.
# Settings are backed up and restored; the installed Knack is restarted afterwards.
param([string]$Exe = "$PSScriptRoot\..\dist\Knack.exe")
$ErrorActionPreference = 'Stop'

$work = Join-Path $env:TEMP 'knack-close-test'
New-Item -ItemType Directory -Force $work | Out-Null
function New-TestApp($name) {
  $path = Join-Path $work "$name.exe"
  if (-not (Test-Path $path)) {
    Add-Type -OutputAssembly $path -OutputType WindowsApplication -ReferencedAssemblies System.Windows.Forms -TypeDefinition (@'
public static class Program {
  [System.STAThread] public static void Main() {
    var f = new System.Windows.Forms.Form { Text = "NAME", Width = 500, Height = 300, ShowInTaskbar = true };
    System.Windows.Forms.Application.Run(f);
  }
}
'@ -replace 'NAME', $name)
  }
  $path
}
$inScene = New-TestApp 'KnackSceneTest'
$notInScene = New-TestApp 'KnackCloseTest'

$settings = Join-Path $env:APPDATA 'Knack\settings.json'
$backup = "$settings.close-test-backup"
Copy-Item $settings $backup -Force
Get-Process Knack -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 800

$json = Get-Content $settings -Raw | ConvertFrom-Json
$item = [pscustomobject]@{ App = 'KnackSceneTest'; Name = 'Scene test'; Screen = ''; ScreenIndex = 1; Zone = 2; ZoneTo = 2; ExePath = $inScene }
$scene = [pscustomobject]@{ Id = 'test0002'; Name = 'KnackCloseTest'; Apps = @($item); CloseOthers = $true }
$json | Add-Member -NotePropertyName Scenes -NotePropertyValue @($scene) -Force
$json | Add-Member -NotePropertyName KeepOpen -NotePropertyValue @('WindowsTerminal') -Force
[IO.File]::WriteAllText($settings, ($json | ConvertTo-Json -Depth 20))

$a = Start-Process $inScene -PassThru
$b = Start-Process $notInScene -PassThru
try {
  Start-Sleep -Seconds 2
  $out = Join-Path $work 'would-close.txt'
  Start-Process $Exe -ArgumentList '--test-close', 'KnackCloseTest', "`"$out`"", 'KnackCloseTest' -Wait
  Start-Sleep -Seconds 1
  $list = @(Get-Content $out)
  "would close: $($list -join ', ')"
  "KnackCloseTest listed: $($list -contains 'KnackCloseTest')"
  "KnackSceneTest listed: $($list -contains 'KnackSceneTest')"
  "WindowsTerminal listed: $(@($list | Where-Object { $_ -match 'Terminal' }).Count -gt 0)"
  "KnackCloseTest still running: $(-not $b.HasExited)"
  "KnackSceneTest still running: $(-not $a.HasExited)"
} finally {
  foreach ($p in $a, $b) { if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force } }
  Move-Item $backup $settings -Force
  Start-Process "$env:LOCALAPPDATA\Knack\Knack.exe" -ArgumentList '--tray'
  'Settings restored; installed Knack restarted in the tray.'
}
