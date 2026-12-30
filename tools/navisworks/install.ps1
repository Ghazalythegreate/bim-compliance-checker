# Federated model reader - installer for Navisworks Manage / Simulate 2024, 2025 and 2026.
# Installs for the current Windows user only (no administrator rights needed). Run through Install.cmd.
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$bundle = Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins\BimCheckerNavisworks.bundle'

Write-Host ''
Write-Host 'Federated model reader for Navisworks'
Write-Host '-------------------------------------'
if (Get-Process -Name Roamer -ErrorAction SilentlyContinue) {
    Write-Host 'Navisworks is open. Close it, then run Install.cmd again.'
    exit 1
}
if (Test-Path $bundle) { Remove-Item $bundle -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Split-Path $bundle) | Out-Null
Copy-Item (Join-Path $here 'BimCheckerNavisworks.bundle') $bundle -Recurse
# Files from the internet are blocked by Windows until unblocked.
Get-ChildItem $bundle -Recurse -File | Unblock-File
Write-Host 'Installed for Navisworks 2024, 2025 and 2026 (Manage or Simulate).'
Write-Host 'Open Navisworks, open the federated model, then: Tool add-ins tab > Read federated model'
