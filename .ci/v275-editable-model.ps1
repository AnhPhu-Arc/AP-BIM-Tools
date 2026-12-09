param([Parameter(Mandatory=$true)][string]$CadExportRoot)
$ErrorActionPreference='Stop'
$utf8=New-Object System.Text.UTF8Encoding($true,$true)
function One([string]$s,[string]$a,[string]$b){if(([regex]::Matches($s,[regex]::Escape($a))).Count -ne 1){throw "2.7.5 source mismatch: $a"};return $s.Replace($a,$b)}
$root=Split-Path $PSScriptRoot -Parent
Copy-Item -LiteralPath (Join-Path $root 'cad-editable\EditableModel.cs') -Destination (Join-Path $CadExportRoot 'Cad\EditableModel.cs') -Force
# Core is a separate linked-source project, not the Cad SDK default glob.
$core=Join-Path $CadExportRoot 'Core\Core.csproj'
$cs=[IO.File]::ReadAllText($core,$utf8)
$cs=One $cs '</Project>' ('<ItemGroup><Compile Include="..\Cad\EditableModel.cs" Link="EditableModel.cs" /></ItemGroup>'+[Environment]::NewLine+'</Project>')
[IO.File]::WriteAllText($core,$cs,$utf8)

$p=Join-Path $CadExportRoot 'Cad\Processor.cs'
$s=[IO.File]::ReadAllText($p,$utf8)
$s=One $s 'MergeFlattened(success,merged,v,j.Columns,j.Gap,Say,sheetFrames,sheetEnvelopes,originalClips);' 'MergeEditable(success,merged,v,j.Columns,j.Gap,Say,sheetFrames,sheetEnvelopes,originalClips);'
[IO.File]::WriteAllText($p,$s,$utf8)
$m=Join-Path $CadExportRoot 'Cad\ModelMerge.cs'
$s=[IO.File]::ReadAllText($m,$utf8)
$s=One $s 'MergeFlattened(new List<SheetItem>{new SheetItem{Number="CLIP-RECOVERY",FinalDwg=damagedPath},new SheetItem{Number="CLIP-SECOND",FinalDwg=second}},mergedClips,DwgVersion.AC1032,2,10,report,probeFrames,probeEnvelopes,fixtureClips);' 'MergeEditable(new List<SheetItem>{new SheetItem{Number="CLIP-RECOVERY",FinalDwg=damagedPath},new SheetItem{Number="CLIP-SECOND",FinalDwg=second}},mergedClips,DwgVersion.AC1032,2,10,report,probeFrames,probeEnvelopes,fixtureClips);using(var physicalFixture=new Database(true,true))EditableGeometryProbe(physicalFixture,report);'
$s=One $s 'PASS: projected viewport clip rebuilt after deliberate loss; merged DWG reopened.' 'PASS: native editable projection after deliberate loss of staged filter; merged DWG reopened.'
[IO.File]::WriteAllText($m,$s,$utf8)
$c=Join-Path $CadExportRoot 'Revit\Command.cs'
$s=[IO.File]::ReadAllText($c,$utf8)
$s=One $s 'C - Một DWG / Model (chạy nền)' 'C - Một DWG / Model chỉnh sửa trực tiếp'
# Restore saved mode C from previous versions after the display name changes.
$s=One $s 'string saved=LastExportSettings.Get(p,key,"");if(saved.Length==0)return;' 'string saved=LastExportSettings.Get(p,key,"");if(saved.Length==0)return;if(key=="mode"&&saved.StartsWith("C - Một DWG / Model",StringComparison.Ordinal))saved="C - Một DWG / Model chỉnh sửa trực tiếp";'
[IO.File]::WriteAllText($c,$s,$utf8)
Write-Host 'V2.7.5 Editable Model production route: native geometry, physical viewport trimming, no generated XCLIP, no automatic loss of complex native object types.'
