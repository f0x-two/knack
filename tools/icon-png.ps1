# Writes the largest image in Assets\Knack.ico as docs\img\icon.png (for the website).
# The .ico stores PNG frames, so the biggest frame's bytes are copied out as-is.
$bytes = [IO.File]::ReadAllBytes((Join-Path $PSScriptRoot '..\Assets\Knack.ico'))
$count = [BitConverter]::ToUInt16($bytes, 4)
$best = $null
for ($i = 0; $i -lt $count; $i++) {
  $o = 6 + 16 * $i
  $w = if ($bytes[$o] -eq 0) { 256 } else { $bytes[$o] }
  $size = [BitConverter]::ToInt32($bytes, $o + 8); $off = [BitConverter]::ToInt32($bytes, $o + 12)
  if (-not $best -or $w -gt $best.W) { $best = @{ W = $w; Size = $size; Off = $off } }
}
$png = New-Object byte[] $best.Size
[Array]::Copy($bytes, $best.Off, $png, 0, $best.Size)
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot '..\docs\img\icon.png'), $png)
"wrote $($best.W)px icon"
