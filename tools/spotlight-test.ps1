# Live test for Spotlight using two throwaway windows (none of the user's windows are touched):
#  opens KnackCloseTest, then KnackSceneTest (so it's active), runs `Knack.exe --test-spotlight`, which refuses unless
#  KnackSceneTest is the active window, dims around it for about a second, follows KnackCloseTest, and turns off.
# The screen is dimmed briefly while it runs. Needs the test apps built by tools\close-test.ps1.
param([string]$Exe = "$PSScriptRoot\..\dist\Knack.exe")
$ErrorActionPreference = 'Stop'
$work = Join-Path $env:TEMP 'knack-close-test'
$b = Start-Process (Join-Path $work 'KnackCloseTest.exe') -PassThru
Start-Sleep -Milliseconds 800
$a = Start-Process (Join-Path $work 'KnackSceneTest.exe') -PassThru
try {
  Start-Sleep -Milliseconds 1200
  $out = Join-Path $work 'spotlight.txt'
  Start-Process $Exe -ArgumentList '--test-spotlight', "`"$out`"" -Wait
  Get-Content $out
} finally {
  foreach ($p in $a, $b) { if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force } }
}
