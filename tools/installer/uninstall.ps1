# Removes the BIM compliance checker: the app and the add-ins. Your rule sets, profiles, settings and log in %APPDATA%\BimChecker\Rules are kept.
$ErrorActionPreference = 'Continue'
$root = Join-Path $env:APPDATA 'BimChecker'
$open = @(Get-Process -Name 'acad', 'Revit' -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq (Get-Process -Id $PID).SessionId })
if ($open.Count -gt 0) {
    Write-Host 'Nothing was removed: Civil 3D (or AutoCAD) or Revit is still open.'
    Write-Host 'Save your work, close it, and run Uninstall.cmd again.'
    exit 1
}
Get-Process -Name 'BimChecker.Reader', 'BIM Checker' -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq (Get-Process -Id $PID).SessionId } | Stop-Process -Force -ErrorAction SilentlyContinue
$parts = @((Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins\BimChecker.bundle'), (Join-Path $root 'Reader'), (Join-Path $root 'App'),
    (Join-Path ([Environment]::GetFolderPath('Desktop')) 'BIM Checker.lnk'), (Join-Path ([Environment]::GetFolderPath('Programs')) 'BIM Checker.lnk'))
foreach ($v in '2024', '2025', '2026') {
    $parts += Join-Path $env:APPDATA "Autodesk\Revit\Addins\$v\BimChecker.addin"
    $parts += Join-Path $root "Revit$v"
}
foreach ($p in $parts) { if (Test-Path $p) { Remove-Item $p -Recurse -Force -ErrorAction SilentlyContinue } }
# Say "removed" only when it is true.
$left = @($parts | Where-Object { Test-Path $_ })
if ($left.Count -gt 0) {
    Write-Host 'NOT removed completely. These are still there (a program is using them, or Windows refused):'
    foreach ($p in $left) { Write-Host "  $p" }
    Write-Host 'Restart the computer and run Uninstall.cmd again, or delete them by hand.'
    exit 1
}
Write-Host 'BIM compliance checker removed (checked: no program files left). Rule sets and settings are still in' $root
