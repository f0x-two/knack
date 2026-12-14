# End-to-end update test of the installed copy: serves a locally built newer Knack.exe from a feed folder, quits the
# running Knack properly, starts the installed copy pointed at that feed (it checks 20 s after start), then reports
# whether it updated and came back by itself.
# Usage: update-test.ps1 -Feed <folder with the newer Knack.exe> -Version 0.11.1
param([string]$Feed, [string]$Version, [int]$Port = 8765, [int]$WaitSeconds = 90)
$ErrorActionPreference = 'Stop'
$exe = Join-Path $Feed 'Knack.exe'
$sha = (Get-FileHash $exe -Algorithm SHA256).Hash
$json = @{ version = $Version; url = "http://127.0.0.1:$Port/Knack.exe"; sha256 = $sha; notes = 'test' } | ConvertTo-Json
Set-Content -Path (Join-Path $Feed 'latest.json') -Value $json -Encoding ascii

$server = Start-Process python -ArgumentList '-m', 'http.server', $Port, '--bind', '127.0.0.1' -WorkingDirectory $Feed -WindowStyle Hidden -PassThru
Start-Sleep 2
& (Join-Path $PSScriptRoot 'quit-knack.ps1')

$installed = Join-Path $env:LOCALAPPDATA 'Knack\Knack.exe'
$env:KNACK_UPDATE_FEED = "http://127.0.0.1:$Port/latest.json"
$old = Start-Process $installed -ArgumentList '--tray' -PassThru
Remove-Item Env:KNACK_UPDATE_FEED
$start = Get-Date
"started $((Get-Item $installed).VersionInfo.ProductVersion) pid $($old.Id); waiting up to $WaitSeconds s"
while (((Get-Date) - $start).TotalSeconds -lt $WaitSeconds) {
    Start-Sleep 3
    $v = (Get-Process Knack -ErrorAction SilentlyContinue | ForEach-Object { "pid $($_.Id) " + $_.MainModule.FileVersionInfo.ProductVersion }) -join '; '
    "{0,3:N0}s  running: {1}" -f ((Get-Date) - $start).TotalSeconds, $(if ($v) { $v } else { '(none)' })
    if ($old.HasExited -and $v -like "*$Version*") { break }
}
Stop-Process -Id $server.Id -ErrorAction SilentlyContinue
"old exited: $($old.HasExited) (code $(if ($old.HasExited) { $old.ExitCode }))"
"file version now: " + (Get-Item $installed).VersionInfo.ProductVersion
"leftover .old: $(Test-Path ($installed + '.old'))"
