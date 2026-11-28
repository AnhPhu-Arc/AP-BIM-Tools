# Prepare CAD Export ribbon for both editions without altering the export engine.
param([Parameter(Mandatory=$true)][string]$CadExportRoot)
$ErrorActionPreference='Stop'
$utf8=New-Object System.Text.UTF8Encoding($true,$true)
$files=@(Get-ChildItem -LiteralPath (Join-Path $CadExportRoot 'Revit') -Recurse -File -Filter '*.cs'|Where-Object{[IO.File]::ReadAllText($_.FullName,$utf8) -match '\bclass\s+App\s*:\s*IExternalApplication\b'})
if($files.Count -ne 1){throw "Cannot identify original CAD ribbon App source ($($files.Count))"}
$file=$files[0].FullName
$s=[IO.File]::ReadAllText($file,$utf8)
Write-Host "Original CAD ribbon source: $file"
Write-Host $s
# Extract the original ribbon tab literal, including its exact capitalization/spacing.
$tabMatches=@([regex]::Matches($s,'(?i)"AP[- ]?GEN"')|ForEach-Object {$_.Value}|Sort-Object -Unique)
if($tabMatches.Count -ne 1){throw "Cannot identify unique original AP Gen tab literal: $($tabMatches -join ', ')"}
$tab=$tabMatches[0]
# Make the existing startup safe on a clean Revit session as well as when Full
# has already created the same tab. Only inject if no existing tab creation.
if($s -notmatch '\bCreateRibbonTab\s*\('){
 $rx=[regex]'\bResult\s+OnStartup\s*\(\s*(?:Autodesk\.Revit\.UI\.)?UIControlledApplication\s+([A-Za-z_][A-Za-z0-9_]*)\s*\)\s*\{'
 $m=$rx.Matches($s)
 if($m.Count -ne 1){throw 'Cannot locate unambiguous CAD OnStartup method'}
 $app=$m[0].Groups[1].Value
 $i=$m[0].Index+$m[0].Length
 $insert=[Environment]::NewLine+"   try { $app.CreateRibbonTab($tab); } catch (Autodesk.Revit.Exceptions.ArgumentException) { }"+[Environment]::NewLine
 $s=$s.Insert($i,$insert)
 [IO.File]::WriteAllText($file,$s,$utf8)
}
if($s -notmatch '\bCreateRibbonTab\s*\('){throw 'Ribbon startup verification failed'}
Write-Host "CAD ribbon tab: $tab"
