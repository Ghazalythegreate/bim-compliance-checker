# BIM compliance checker - installer for Revit 2024/2025/2026 and Civil 3D 2024/2025/2026.
# Installs for the current Windows user only (no administrator rights needed). Run through Install.cmd.
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = Join-Path $env:APPDATA 'BimChecker'
$version = '@VERSION@'
$addinId = 'B1C7E2A4-5D3F-4E8B-9A61-2C4D8F0E7B35'

function Say($text) { Write-Host $text }

Say ''
Say "BIM compliance checker, version $version - installing for $($env:USERNAME)"
Say '----------------------------------------------------'

# 0. Files in use cannot be replaced: a half-replaced add-in is worse than none.
$open = @(Get-Process -Name 'acad', 'Revit' -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq (Get-Process -Id $PID).SessionId })
if ($open.Count -gt 0) {
    Say 'Nothing was installed: Civil 3D (or AutoCAD) or Revit is still open.'
    Say 'Save your work, close it, and run Install.cmd again.'
    Say 'If you see no window of it, look for acad.exe or Revit.exe in the Task Manager.'
    exit 1
}

# 1. Revit add-in: program files per version and a manifest in each Revit Addins folder.
foreach ($v in '2024', '2025', '2026') {
    $src = Join-Path $here "Revit$v"
    if (-not (Test-Path $src)) { continue }
    $dst = Join-Path $root "Revit$v"
    if (Test-Path $dst) { Remove-Item $dst -Recurse -Force }
    Copy-Item $src $dst -Recurse
    $addins = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$v"
    New-Item -ItemType Directory -Force -Path $addins | Out-Null
    $dll = Join-Path $dst 'BimChecker.Revit.dll'
    @"
<?xml version="1.0" encoding="utf-8"?>
<RevitAddIns>
  <AddIn Type="Application">
    <Name>BIM compliance checker</Name>
    <Assembly>$dll</Assembly>
    <AddInId>$addinId</AddInId>
    <FullClassName>BimChecker.Revit.App</FullClassName>
    <VendorId>BIMC</VendorId>
    <VendorDescription>BIM compliance checker</VendorDescription>
  </AddIn>
</RevitAddIns>
"@ | Set-Content -Path (Join-Path $addins 'BimChecker.addin') -Encoding UTF8
    Say "  Revit $v       installed"
}

# 2. Civil 3D add-in: an autoloader bundle; Civil 3D picks the right version folder.
$bundle = Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins\BimChecker.bundle'
if (Test-Path $bundle) { Remove-Item $bundle -Recurse -Force }
$components = ''
$series = @{ '2024' = 'R24.3'; '2025' = 'R25.0'; '2026' = 'R25.1' }
foreach ($v in '2024', '2025', '2026') {
    $src = Join-Path $here "Civil3D$v"
    if (-not (Test-Path $src)) { continue }
    $dst = Join-Path $bundle "Contents\$v"
    New-Item -ItemType Directory -Force -Path (Split-Path $dst) | Out-Null
    Copy-Item $src $dst -Recurse
    $s = $series[$v]
    $components += @"
  <Components Description="Civil 3D $v">
    <RuntimeRequirements OS="Win64" Platform="Civil3D" SeriesMin="$s" SeriesMax="$s" />
    <ComponentEntry AppName="BimChecker$v" Version="$version.0" ModuleName="./Contents/$v/BimChecker.Civil3D.dll" AppDescription="BIM compliance checker" LoadOnAutoCADStartup="True">
      <Commands GroupName="BIMCHECKER">
        <Command Local="BIMCHECK" Global="BIMCHECK" />
      </Commands>
    </ComponentEntry>
  </Components>

"@
    Say "  Civil 3D $v    installed"
}
@"
<?xml version="1.0" encoding="utf-8"?>
<ApplicationPackage SchemaVersion="1.0" AutodeskProduct="AutoCAD" ProductType="Application" Name="BIM compliance checker"
  AppVersion="$version.0" Description="Checks drawings against client BIM checklists (read-only)." Author="BIM compliance checker"
  ProductCode="{6F0C2B7E-8D41-4A9C-B3E5-1D7A2C9F4E60}" UpgradeCode="{2A8E5C13-7B9D-4F02-A6C4-E91B3D5F7A28}">
  <CompanyDetails Name="BIM compliance checker" />
$components</ApplicationPackage>
"@ | Set-Content -Path (Join-Path $bundle 'PackageContents.xml') -Encoding UTF8

# 2b. The app, with the background reader beside it. No Civil 3D is needed to start it.
$src = Join-Path $here 'App'
if (Test-Path $src) {
    Get-Process -Name 'BimChecker.Reader', 'BIM Checker' -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq (Get-Process -Id $PID).SessionId } | Stop-Process -Force -ErrorAction SilentlyContinue
    foreach ($old in 'App', 'Reader') {
        $dst = Join-Path $root $old
        if (Test-Path $dst) { Start-Sleep -Milliseconds 500; Remove-Item $dst -Recurse -Force }
    }
    $dst = Join-Path $root 'App'
    Copy-Item $src $dst -Recurse
    $exe = Join-Path $dst 'BIM Checker.exe'
    try {
        $shell = New-Object -ComObject WScript.Shell
        foreach ($place in [Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('Programs')) {
            $link = $shell.CreateShortcut((Join-Path $place 'BIM Checker.lnk'))
            $link.TargetPath = $exe
            $link.WorkingDirectory = $dst
            $link.Description = "BIM compliance checker $version"
            $link.Save()
        }
        Say '  BIM Checker app installed (shortcut on the desktop and in the Start menu)'
    } catch {
        Say "  BIM Checker app installed. No shortcut could be made: start $exe"
    }
}

# 3. Rule sets and project profiles. Files you already have are kept in a dated backup folder first.
$rulesSrc = Join-Path $here 'Rules'
if (Test-Path $rulesSrc) {
    $rulesDst = Join-Path $root 'Rules'
    New-Item -ItemType Directory -Force -Path $rulesDst | Out-Null
    $backup = Join-Path $rulesDst ('backup-' + (Get-Date -Format 'yyyy-MM-dd-HHmm'))
    foreach ($f in Get-ChildItem $rulesSrc -File) {
        $existing = Join-Path $rulesDst $f.Name
        if (Test-Path $existing) {
            if ((Get-FileHash $existing).Hash -ne (Get-FileHash $f.FullName).Hash) {
                New-Item -ItemType Directory -Force -Path $backup | Out-Null
                Copy-Item $existing $backup
            }
        }
        Copy-Item $f.FullName $rulesDst -Force
    }
    # Rule files replaced by newer ones (9 split hsr-qa per check; 9.1 moved hsr-general into model, graphical and non-graphical) go to the backup folder.
    foreach ($old in @('hsr-qa.rules.json', 'hsr-general.rules.json')) {
        $path = Join-Path $rulesDst $old
        if (Test-Path $path) {
            New-Item -ItemType Directory -Force -Path $backup | Out-Null
            Move-Item $path $backup -Force
            Say "  Old rule set   $old moved to $backup (replaced)"
        }
    }
    Say "  Rule sets      copied to $rulesDst"
}

# 4. Files from the internet are blocked by Windows until unblocked.
Get-ChildItem $root -Recurse -File | Unblock-File
if (Test-Path $bundle) { Get-ChildItem $bundle -Recurse -File | Unblock-File }

Say ''
Say "Done: version $version is installed. Its number is in the window title and in the line Civil 3D writes when it starts."
Say 'Start "BIM Checker" from the desktop: it checks a folder of models and drawings without opening Civil 3D.'
Say 'The add-ins are still there. Open Revit / Civil 3D, then:'
Say '  Civil 3D: type BIMCHECK. It is the only command: pick a folder and check its files.'
Say '            Its buttons "Check the open model" and "Collect data" open the rest.'
Say '  Revit:    BIM Checker tab > Splash screen / Title blocks / Model / Graphical elements / Non-graphical elements'
