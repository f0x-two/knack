# Where Knack stands on a PC: running copies, installed files, recent crash events, error log.
Get-Process Knack -ErrorAction SilentlyContinue | Select-Object Id, StartTime, Path, @{n='V';e={$_.MainModule.FileVersionInfo.ProductVersion}} | Format-List
Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Knack') -Recurse -ErrorAction SilentlyContinue | Select-Object FullName, Length, LastWriteTime | Format-Table -AutoSize
$exe = Join-Path $env:LOCALAPPDATA 'Knack\Knack.exe'
if (Test-Path $exe) { 'installed version: ' + (Get-Item $exe).VersionInfo.ProductVersion }
Get-WinEvent -FilterHashtable @{LogName='Application'; StartTime=(Get-Date).AddHours(-12)} -ErrorAction SilentlyContinue |
    Where-Object { $_.Message -match 'Knack' } | Select-Object -First 4 TimeCreated, Id, @{n='Msg';e={$_.Message.Substring(0,[Math]::Min(600,$_.Message.Length))}} | Format-List
$log = Join-Path $env:APPDATA 'Knack\errors.log'
if (Test-Path $log) { 'errors.log:'; Get-Content $log -Tail 20 }
