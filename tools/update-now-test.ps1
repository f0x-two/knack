# Tests the manual Update now path: serves a newer Knack.exe on the local feed the running (test) Knack already
# points at, presses Ctrl+Win+Alt+U, and reports whether the new version comes back by itself.
# Usage: update-now-test.ps1 -Feed <folder with the newer Knack.exe> -Version 0.11.2
param([string]$Feed, [string]$Version, [int]$Port = 8765, [int]$WaitSeconds = 60)
$exe = Join-Path $Feed 'Knack.exe'
$sha = (Get-FileHash $exe -Algorithm SHA256).Hash
$json = @{ version = $Version; url = "http://127.0.0.1:$Port/Knack.exe"; sha256 = $sha; notes = 'test' } | ConvertTo-Json
Set-Content -Path (Join-Path $Feed 'latest.json') -Value $json -Encoding ascii
$server = Start-Process python -ArgumentList '-m', 'http.server', $Port, '--bind', '127.0.0.1' -WorkingDirectory $Feed -WindowStyle Hidden -PassThru
Start-Sleep 2
$old = Get-Process Knack | Select-Object -First 1
"running before: pid $($old.Id) $($old.MainModule.FileVersionInfo.ProductVersion)"
& (Join-Path $PSScriptRoot 'press-update-key.ps1')
$start = Get-Date
while (((Get-Date) - $start).TotalSeconds -lt $WaitSeconds) {
    Start-Sleep 2
    $v = (Get-Process Knack -ErrorAction SilentlyContinue | ForEach-Object { "pid $($_.Id) " + $_.MainModule.FileVersionInfo.ProductVersion }) -join '; '
    "{0,3:N0}s  running: {1}" -f ((Get-Date) - $start).TotalSeconds, $(if ($v) { $v } else { '(none)' })
    if ($v -like "*$Version*" -and -not (Get-Process -Id $old.Id -ErrorAction SilentlyContinue)) { break }
}
Stop-Process -Id $server.Id -ErrorAction SilentlyContinue
$log = Join-Path $env:APPDATA 'Knack\errors.log'
if (Test-Path $log) { 'errors.log:'; Get-Content $log -Tail 20 }
