# End-to-end check of the updater: runs the 0.2.0 test install against a local feed that offers 0.2.1,
# waits for it to download, swap and restart, then reports what's running. Expects the feed on 127.0.0.1:8799.
param([string]$Dir = "$env:TEMP\knack-upd")
$exe = Join-Path $Dir 'install\Knack.exe'
Get-Process Knack -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep 1
$env:KNACK_UPDATE_FEED = 'http://127.0.0.1:8799/latest.json'
$p = Start-Process $exe -ArgumentList '--tray' -PassThru
"started $((Get-Item $exe).VersionInfo.ProductVersion) pid $($p.Id)"
for ($i = 0; $i -lt 60; $i++) {
    Start-Sleep 1
    $now = Get-Process Knack -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }
    if ($p.HasExited -and $now) { break }
}
Start-Sleep 3
$now = Get-Process Knack -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }
"old process exited: $($p.HasExited)"
"running now: pid $($now.Id) version $((Get-Item $exe).VersionInfo.ProductVersion)"
"leftover .old: $(Test-Path ($exe + '.old'))"
"updates folder: $((Get-ChildItem "$env:LOCALAPPDATA\Knack\updates" -ErrorAction SilentlyContinue | Measure-Object).Count) files"
