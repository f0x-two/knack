# Ask the running Knack to quit properly (pinned and faded windows go back to normal), like the uninstaller does.
try {
    $e = [System.Threading.EventWaitHandle]::OpenExisting('Knack.Quit.v1')
    [void]$e.Set()
    Get-Process Knack -ErrorAction SilentlyContinue | ForEach-Object { [void]$_.WaitForExit(5000) }
    'quit'
} catch { 'not running' }
