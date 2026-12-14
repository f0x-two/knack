# Is Knack's main window visible? Lists visible top-level windows owned by Knack processes.
Add-Type -Namespace K -Name W -MemberDefinition @'
public delegate bool EnumProc(System.IntPtr h, System.IntPtr l);
[DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc f, System.IntPtr l);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(System.IntPtr h);
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(System.IntPtr h, out uint pid);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(System.IntPtr h, System.Text.StringBuilder s, int n);
'@
$ids = @(Get-Process Knack -ErrorAction SilentlyContinue | ForEach-Object Id)
$found = New-Object System.Collections.Generic.List[string]
[K.W]::EnumWindows({ param($h, $l)
    $procId = 0; [void][K.W]::GetWindowThreadProcessId($h, [ref]$procId)
    if ($ids -contains $procId -and [K.W]::IsWindowVisible($h)) {
        $sb = New-Object System.Text.StringBuilder 256; [void][K.W]::GetWindowText($h, $sb, 256)
        $found.Add("pid $procId '$($sb.ToString())'")
    }
    $true }, [IntPtr]::Zero) | Out-Null
if ($found.Count) { $found } else { 'no visible Knack windows' }
