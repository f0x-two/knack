# Renders the Scenes page with a sample scene (settings backed up and restored; no windows touched).
param([string]$Exe, [string]$Out)
$ErrorActionPreference = 'Stop'
$settings = Join-Path $env:APPDATA 'Knack\settings.json'
$backup = "$settings.snap-backup"
Copy-Item $settings $backup -Force
try {
  $json = Get-Content $settings -Raw | ConvertFrom-Json
  $a = [pscustomobject]@{ App = 'Discord'; Name = 'Discord'; Screen = '\\.\DISPLAY1'; ScreenIndex = 1; Zone = 0; ZoneTo = 0; ExePath = 'C:\x\Discord.exe' }
  $b = [pscustomobject]@{ App = 'Spotify'; Name = 'Spotify'; Screen = '\\.\DISPLAY1'; ScreenIndex = 1; Zone = 2; ZoneTo = 2; ExePath = 'C:\x\Spotify.exe' }
  $c = [pscustomobject]@{ App = 'opera'; Name = 'Opera GX'; Screen = '\\.\DISPLAY1'; ScreenIndex = 1; Zone = 1; ZoneTo = 1; ExePath = $null }
  $json | Add-Member -NotePropertyName Scenes -NotePropertyValue @([pscustomobject]@{ Id = 'snap0001'; Name = 'Gaming'; Apps = @($a, $b, $c) }) -Force
  [IO.File]::WriteAllText($settings, ($json | ConvertTo-Json -Depth 20))
  Start-Process $Exe -ArgumentList '--snapshot', "`"$Out`"" -Wait
} finally { Move-Item $backup $settings -Force }
