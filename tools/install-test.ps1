# Install / uninstall test under a throwaway name ("KnackTest") and folder, so the real install is untouched:
# checks the copied exe, Start menu shortcut, Settings → Apps entry and start-with-Windows entry, then that the
# uninstall removes all of them and the folder.
param([string]$Exe = "$PSScriptRoot\..\dist\Knack.exe")
$ErrorActionPreference = 'Stop'
$name = 'KnackTest'
$dir = Join-Path $env:TEMP 'knack-install-test'
$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) "$name.lnk"
$uninst = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$name"
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }

Start-Process $Exe -ArgumentList '--install-test', "`"$dir`"", $name -Wait
$installed = Join-Path $dir 'Knack.exe'
"exe copied: $(Test-Path $installed) (version $((Get-Item $installed -ErrorAction SilentlyContinue).VersionInfo.FileVersion))"
$sh = (New-Object -ComObject WScript.Shell).CreateShortcut($lnk)
"shortcut: $(Test-Path $lnk) -> $($sh.TargetPath)"
$u = Get-ItemProperty $uninst -ErrorAction SilentlyContinue
"apps entry: $($null -ne $u) name=$($u.DisplayName) version=$($u.DisplayVersion) uninstall=$($u.UninstallString)"
"start with Windows: $((Get-ItemProperty $run -ErrorAction SilentlyContinue).$name)"

Start-Process $Exe -ArgumentList '--uninstall-test', "`"$dir`"", $name -Wait
Start-Sleep -Seconds 4
"after uninstall: shortcut=$(Test-Path $lnk) apps entry=$(Test-Path $uninst) run=$($null -ne (Get-ItemProperty $run).$name) folder=$(Test-Path $dir)"
"real install untouched: $(Test-Path "$env:LOCALAPPDATA\Knack\Knack.exe"), run entry: $((Get-ItemProperty $run).Knack)"
