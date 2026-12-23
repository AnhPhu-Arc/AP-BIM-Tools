param(
  [string]$Version = '2.7.27',
  [string]$StageDir = $(if ($env:AP_STAGE_DIR) { $env:AP_STAGE_DIR } elseif ($env:RUNNER_TEMP) { Join-Path $env:RUNNER_TEMP 'ap-cad-build\multihost-stage' } else { Join-Path (Get-Location).Path '.build-work\multihost-stage' })
)
$ErrorActionPreference = 'Stop'
$root = (Get-Location).Path
$logdir = Join-Path $root 'output\installer-tests'
New-Item -ItemType Directory -Force $logdir | Out-Null
$standalone = Join-Path $root "output\AP-CAD-Export-$Version-Standalone-RC.msi"
$full = Join-Path $root "output\AP-BIM-Tools-$Version-Full-RC.msi"
$userRoot = Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'Autodesk\Revit\Addins'
$machineRoot = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'Autodesk\Revit\Addins'
$settingsDir = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'AP-BIM Tools\CAD Export'
$settings = Join-Path $settingsDir 'last-export.xml'
$sheetSelections = Join-Path $settingsDir 'last-sheet-selections.xml'
$legacyNames = @('AP.BimTools.addin', 'zzz.AP.BimTools.CadExport.addin')
$settingsFixture = '<CadExportSettings schema="1"><Option key="gap" value="50" /></CadExportSettings>'
$selectionFixture = '<CadExportSheetSelections schema="1"><Project key="D:\A.rvt" source="Tất cả Sheet" updated="2026-12-22T00:00:00Z"><Sheet uid="u1" number="A101" /></Project></CadExportSheetSelections>'

function Assert([bool]$condition, [string]$message) { if (!$condition) { throw $message } }
function InstalledAP {
  @(
    Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
      Where-Object { $_.DisplayName -match '^AP[ -](BIM[ -]?Tools|CAD Export)( |$)' -and $_.Publisher -match 'AP' }
  )
}
function RunMsi([string]$operation, [string]$msi, [string]$step) {
  $log = Join-Path $logdir "$step.log"
  $p = Start-Process msiexec.exe -ArgumentList @($operation, ('"' + $msi + '"'), '/qn', '/norestart', ('/l*v "' + $log + '"')) -Wait -PassThru
  if ($p.ExitCode -ne 0) { throw "MSI $step exit $($p.ExitCode); see $log" }
  Write-Host "MSI $step PASS"
}
function SeedLegacy([bool]$machine) {
  foreach ($y in 2023..2027) {
    $ud = Join-Path $userRoot "$y"; $md = Join-Path $machineRoot "$y"
    New-Item -ItemType Directory -Force $ud | Out-Null
    foreach ($n in $legacyNames) { Set-Content -LiteralPath (Join-Path $ud $n) -Value 'legacy AP manifest fixture' -Encoding ASCII }
    if ($machine) { New-Item -ItemType Directory -Force $md | Out-Null; Set-Content -LiteralPath (Join-Path $md 'AP.BimTools.addin') -Value 'unregistered AP Full fixture' -Encoding ASCII }
  }
}
function Verify([string]$edition, [string]$ExpectedVersion = $Version) {
  foreach ($y in 2023..2027) {
    $ud = Join-Path $userRoot "$y"; $md = Join-Path $machineRoot "$y"
    foreach ($n in $legacyNames) { Assert (!(Test-Path -LiteralPath (Join-Path $ud $n))) "User legacy manifest remains: $y/$n" }
    $hasCad = $edition -ne 'None'; $hasFull = $edition -eq 'Full'
    Assert ((Test-Path -LiteralPath (Join-Path $md 'zzz.AP.BimTools.CadExport.addin')) -eq $hasCad) "Machine CAD manifest mismatch: $edition/$y"
    Assert ((Test-Path -LiteralPath (Join-Path $md 'AP.BimTools.addin')) -eq $hasFull) "Machine Full manifest mismatch: $edition/$y"
    if ($hasCad) { Assert (Test-Path -LiteralPath (Join-Path $md 'AP.CadExport\CadSheetExport.Revit.dll')) "CAD DLL absent: $y" }
    foreach ($dir in @($ud, $md)) {
      Assert ((Get-Content -LiteralPath (Join-Path $dir 'UnrelatedVendor.addin') -Raw).Trim() -eq 'DO NOT REMOVE') "Unrelated addin modified: $dir"
    }
    Assert ((Get-Content -LiteralPath (Join-Path $ud 'AP.BimTools\user-data.txt') -Raw).Trim() -eq 'PRESERVE DATA') "Legacy user data deleted: $y"
  }
  Assert ((Get-Content -LiteralPath $settings -Raw).Trim() -eq $settingsFixture) 'CAD settings changed'
  Assert ((Get-Content -LiteralPath $sheetSelections -Raw -Encoding UTF8).Trim() -eq $selectionFixture) 'CAD sheet selections changed'
  $apps = @(InstalledAP)
  if ($edition -eq 'None') {
    Assert ($apps.Count -eq 0) 'AP product still registered after uninstall'
  } else {
    Assert ($apps.Count -eq 1) "Expected one installed edition, got $($apps.Count): $($apps.DisplayName -join ', ')"
    Assert ($apps[0].DisplayVersion -eq $ExpectedVersion) "Wrong MSI version: $($apps[0].DisplayVersion)"
    if ($edition -eq 'Standalone') { Assert ($apps[0].DisplayName -match '^AP CAD Export') 'Standalone product registration incorrect' }
    else { Assert ($apps[0].DisplayName -match '^AP[ -]BIM') 'Full product registration incorrect' }
  }
  if ($edition -ne 'None' -and $ExpectedVersion -eq $Version) {
    foreach ($y in 2023..2027) {
      $rel = "$y\AP.CadExport\CadSheetExport.Revit.dll"
      $actual = Join-Path $machineRoot $rel
      $expected = Join-Path (Join-Path $StageDir 'Revit') $rel
      Assert ((Get-FileHash -LiteralPath $actual).Hash -eq (Get-FileHash -LiteralPath $expected).Hash) "Stale Revit CAD DLL: $y"
    }
    $engineRoot = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'AP-BIM Tools\CAD Engine'
    $head = Join-Path $StageDir 'Headless'
    foreach ($f in Get-ChildItem -LiteralPath $head -Recurse -File -Filter 'CadSheetExport.HeadlessEngine.dll') {
      $rel = $f.FullName.Substring($head.Length + 1)
      $actual = Join-Path $engineRoot $rel
      Assert ((Test-Path -LiteralPath $actual) -and (Get-FileHash -LiteralPath $actual).Hash -eq (Get-FileHash -LiteralPath $f.FullName).Hash) "Stale headless engine: $rel"
    }
  }
  Write-Host "PASS: $edition $ExpectedVersion registration, payload hashes, all five host manifests, unrelated addins and user settings/sheet selections preserved"
}

Assert ($env:GITHUB_ACTIONS -eq 'true') 'Installer test must run on disposable GitHub Actions runner'
Assert (@(InstalledAP).Count -eq 0) 'Runner already contains an AP installation'
foreach ($y in 2023..2027) {
  $ud = Join-Path $userRoot "$y"; $md = Join-Path $machineRoot "$y"
  foreach ($dir in @($ud, $md)) { New-Item -ItemType Directory -Force $dir | Out-Null; Set-Content -LiteralPath (Join-Path $dir 'UnrelatedVendor.addin') -Value 'DO NOT REMOVE' -Encoding ASCII }
  $data = Join-Path $ud 'AP.BimTools'; New-Item -ItemType Directory -Force $data | Out-Null; Set-Content -LiteralPath (Join-Path $data 'user-data.txt') -Value 'PRESERVE DATA' -Encoding ASCII
}
New-Item -ItemType Directory -Force $settingsDir | Out-Null
Set-Content -LiteralPath $settings -Value $settingsFixture -Encoding ASCII
Set-Content -LiteralPath $sheetSelections -Value $selectionFixture -Encoding UTF8
try {
  if ($env:AP_PREVIOUS_MSI_DIR) {
    foreach ($e in @('Standalone', 'Full')) {
      $pattern = if ($e -eq 'Standalone') { 'AP-CAD-Export-*-Standalone-RC.msi' } else { 'AP-BIM-Tools-*-Full-RC.msi' }
      $old = @(Get-ChildItem -LiteralPath $env:AP_PREVIOUS_MSI_DIR -Recurse -File -Filter $pattern)
      Assert ($old.Count -eq 1) "Previous $e MSI missing or ambiguous"
      $new = if ($e -eq 'Standalone') { $standalone } else { $full }
      RunMsi '/i' $old[0].FullName "upgrade-$e-01-old"
      Verify $e $env:AP_PREVIOUS_VERSION
      SeedLegacy $false
      RunMsi '/i' $new "upgrade-$e-02-install-over"
      Verify $e
      RunMsi '/x' $new "upgrade-$e-03-cleanup"
      Verify 'None'
    }
  }
  SeedLegacy $true
  RunMsi '/i' $standalone '01-clean-standalone-with-legacy'
  Verify 'Standalone'
  SeedLegacy $false
  RunMsi '/i' $full '02-switch-to-full'
  Verify 'Full'
  SeedLegacy $false
  RunMsi '/i' $standalone '03-switch-to-standalone'
  Verify 'Standalone'
  RunMsi '/x' $standalone '04-uninstall-standalone'
  Verify 'None'
  SeedLegacy $false
  RunMsi '/i' $full '05-clean-full-with-legacy'
  Verify 'Full'
  RunMsi '/x' $full '06-uninstall-full'
  Verify 'None'
  'PASS: real MSI installation, upgrade, edition switching, uninstall and settings/sheet-selection preservation.' | Set-Content -Encoding UTF8 (Join-Path $logdir 'result.txt')
} finally {
  foreach ($app in @(InstalledAP)) {
    if ($app.PSChildName -match '^\{[0-9A-Fa-f-]{36}\}$') { Start-Process msiexec.exe -ArgumentList @('/x', $app.PSChildName, '/qn', '/norestart') -Wait }
  }
}
