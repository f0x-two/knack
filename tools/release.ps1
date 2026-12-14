# Publishes a Knack release that every installed copy picks up automatically.
#   tools\release.ps1 -Version 0.2.0 -Notes "Smoother zones, auto-updates"
# Steps: set <Version> in Knack.csproj, publish the single exe, write latest.json (version, url, sha256, notes),
# commit + tag + push, then create the GitHub release with Knack.exe and latest.json attached.
# Installed copies read https://github.com/f0x-two/knack/releases/latest/download/latest.json.
param(
    [Parameter(Mandatory)][string]$Version,
    [string]$Notes = "",
    [string]$Repo = "f0x-two/knack",
    [string]$Dotnet = "$env:USERPROFILE\.dotnet\dotnet.exe"
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
Set-Location $root

if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must look like 1.2.3" }
if (git tag --list "v$Version") { throw "Tag v$Version already exists" }

$proj = Join-Path $root 'Knack.csproj'
$xml = Get-Content $proj -Raw
$xml = [regex]::Replace($xml, '<Version>[^<]*</Version>', "<Version>$Version</Version>")
[System.IO.File]::WriteAllText($proj, $xml)

if (Test-Path dist) { Remove-Item dist -Recurse -Force }
& $Dotnet publish -c Release -o dist | Out-Host
if ($LASTEXITCODE -ne 0) { throw "publish failed" }
Remove-Item dist\*.pdb -ErrorAction SilentlyContinue

$hash = (Get-FileHash dist\Knack.exe -Algorithm SHA256).Hash
$feed = [ordered]@{
    version = $Version
    url     = "https://github.com/$Repo/releases/download/v$Version/Knack.exe"
    sha256  = $hash
    notes   = $Notes
}
[System.IO.File]::WriteAllText((Join-Path $root 'dist\latest.json'), ($feed | ConvertTo-Json), (New-Object System.Text.UTF8Encoding $false))

git add -A
git commit -m "Release $Version" -m $Notes -m "Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>" | Out-Host
git tag "v$Version"
git push origin HEAD --tags | Out-Host
gh release create "v$Version" dist\Knack.exe dist\latest.json --repo $Repo --title "Knack $Version" --notes $Notes | Out-Host
Write-Output "Released $Version ($hash)"
