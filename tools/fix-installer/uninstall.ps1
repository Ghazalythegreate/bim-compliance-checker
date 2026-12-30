# Removes BIM Fix. The BIM compliance checker, if installed, is not touched.
$open = @(Get-Process -Name 'acad' -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq (Get-Process -Id $PID).SessionId })
if ($open.Count -gt 0) { Write-Host 'Nothing was removed: Civil 3D (or AutoCAD) is still open. Close it and run Uninstall.cmd again.'; exit 1 }
$bundle = Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins\BimFix.bundle'
if (Test-Path $bundle) { Remove-Item $bundle -Recurse -Force -ErrorAction SilentlyContinue }
if (Test-Path $bundle) { Write-Host "NOT removed completely: $bundle is still there. Restart the computer and try again."; exit 1 }
Write-Host 'BIM Fix removed.'
