# Removes the BIM compliance checker add-ins. Your rule sets, profiles, settings and log in %APPDATA%\BimChecker\Rules are kept.
$ErrorActionPreference = 'Continue'
$root = Join-Path $env:APPDATA 'BimChecker'
foreach ($v in '2024', '2025', '2026') {
    Remove-Item (Join-Path $env:APPDATA "Autodesk\Revit\Addins\$v\BimChecker.addin") -Force -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $root "Revit$v") -Recurse -Force -ErrorAction SilentlyContinue
}
Remove-Item (Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins\BimChecker.bundle') -Recurse -Force -ErrorAction SilentlyContinue
Write-Host 'BIM compliance checker removed. Rule sets and settings are still in' $root
