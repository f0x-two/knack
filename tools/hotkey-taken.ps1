# Is a hotkey already held by someone (e.g. Knack)? Tries to register it; "taken" means another app owns it.
# Usage: hotkey-taken.ps1 -Key M   (Ctrl+Win+Alt+<Key>)
param([string]$Key = 'M')
Add-Type -Namespace K -Name H -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool RegisterHotKey(System.IntPtr h, int id, uint mods, uint vk);
[DllImport("user32.dll")] public static extern bool UnregisterHotKey(System.IntPtr h, int id);
'@
$mods = 0x2 -bor 0x8 -bor 0x1 -bor 0x4000  # Ctrl, Win, Alt, NoRepeat
$vk = [uint32][char]$Key.ToUpper()
if ([K.H]::RegisterHotKey([IntPtr]::Zero, 0x7777, $mods, $vk)) { [void][K.H]::UnregisterHotKey([IntPtr]::Zero, 0x7777); 'free' } else { 'taken' }
