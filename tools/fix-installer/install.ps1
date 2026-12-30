# BIM Fix - installer for Civil 3D 2024/2025/2026. For the current Windows user only (no administrator rights needed).
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$version = '@VERSION@'
Write-Host ''
Write-Host "BIM Fix, version $version - installing for $($env:USERNAME)"
Write-Host '----------------------------------------------------'
$open = @(Get-Process -Name 'acad' -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq (Get-Process -Id $PID).SessionId })
if ($open.Count -gt 0) {
    Write-Host 'Nothing was installed: Civil 3D (or AutoCAD) is still open.'
    Write-Host 'Save your work, close it, and run Install.cmd again.'
    exit 1
}
$bundle = Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins\BimFix.bundle'
if (Test-Path $bundle) { Remove-Item $bundle -Recurse -Force }
$components = ''
$series = @{ '2024' = 'R24.3'; '2025' = 'R25.0'; '2026' = 'R25.1' }
foreach ($v in '2024', '2025', '2026') {
    $dst = Join-Path $bundle "Contents\$v"
    New-Item -ItemType Directory -Force -Path (Split-Path $dst) | Out-Null
    Copy-Item (Join-Path $here "Civil3D$v") $dst -Recurse
    $s = $series[$v]
    $components += @"
  <Components Description="Civil 3D $v">
    <RuntimeRequirements OS="Win64" Platform="Civil3D" SeriesMin="$s" SeriesMax="$s" />
    <ComponentEntry AppName="BimFix$v" Version="$version.0" ModuleName="./Contents/$v/BimFix.Civil3D.dll" AppDescription="BIM Fix" LoadOnAutoCADStartup="True">
      <Commands GroupName="BIMFIX">
        <Command Local="BIMFIX" Global="BIMFIX" />
      </Commands>
    </ComponentEntry>
  </Components>

"@
    Write-Host "  Civil 3D $v    installed"
}
@"
<?xml version="1.0" encoding="utf-8"?>
<ApplicationPackage SchemaVersion="1.0" AutodeskProduct="AutoCAD" ProductType="Application" Name="BIM Fix"
  AppVersion="$version.0" Description="Applies the ticked rows of a findings Excel to the open model." Author="BIM compliance checker"
  ProductCode="{3E9B7D52-1C64-4F0A-8E27-5A6D9C1B4F83}" UpgradeCode="{C4A1F6E8-92B3-4D75-B0C9-7E3F58D2A614}">
  <CompanyDetails Name="BIM compliance checker" />
$components</ApplicationPackage>
"@ | Set-Content -Path (Join-Path $bundle 'PackageContents.xml') -Encoding UTF8
Get-ChildItem $bundle -Recurse -File | Unblock-File
Write-Host ''
Write-Host "Done: version $version is installed. Open the model in Civil 3D and type BIMFIX."
