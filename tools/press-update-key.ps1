# Presses Knack's Update now shortcut (Ctrl+Win+Alt+U) once. Refuses unless that combination is held by a
# registered hotkey (Knack), so the keys can't reach any other window.
Add-Type -Namespace K -Name I -MemberDefinition @'
[DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, System.UIntPtr extra);
'@
$taken = & (Join-Path $PSScriptRoot 'hotkey-taken.ps1') -Key U
if ($taken -ne 'taken') { 'refused: Ctrl+Win+Alt+U is not held by Knack'; exit 1 }
$UP = 2
foreach ($k in 0x11, 0x5B, 0x12) { [K.I]::keybd_event($k, 0, 0, [UIntPtr]::Zero) }  # Ctrl, Win, Alt down
[K.I]::keybd_event(0x55, 0, 0, [UIntPtr]::Zero); [K.I]::keybd_event(0x55, 0, $UP, [UIntPtr]::Zero)  # U
foreach ($k in 0x12, 0x5B, 0x11) { [K.I]::keybd_event($k, 0, $UP, [UIntPtr]::Zero) }
'pressed'
