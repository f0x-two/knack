# A plain window with a classic title bar, used by drag-test.ps1.
Add-Type -AssemblyName System.Windows.Forms
$f = New-Object System.Windows.Forms.Form
$f.Text = 'KnackTest'
$f.Width = 700
$f.Height = 450
$f.StartPosition = 'CenterScreen'
[System.Windows.Forms.Application]::Run($f)
