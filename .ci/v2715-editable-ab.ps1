param([Parameter(Mandatory=$true)][string]$CadExportRoot)
$ErrorActionPreference='Stop'
$utf8=New-Object System.Text.UTF8Encoding($true,$true)
function One([string]$s,[string]$a,[string]$b){if(([regex]::Matches($s,[regex]::Escape($a))).Count -ne 1){throw "2.7.15 source mismatch: $a"};return $s.Replace($a,$b)}
$root=Split-Path $PSScriptRoot -Parent
Copy-Item -LiteralPath (Join-Path $root 'cad-editable\EditableLayouts.cs') -Destination (Join-Path $CadExportRoot 'Cad\EditableLayouts.cs') -Force
$core=Join-Path $CadExportRoot 'Core\Core.csproj'
$cs=[IO.File]::ReadAllText($core,$utf8)
$cs=One $cs '</Project>' ('<ItemGroup><Compile Include="..\Cad\EditableLayouts.cs" Link="EditableLayouts.cs" /></ItemGroup>'+[Environment]::NewLine+'</Project>')
[IO.File]::WriteAllText($core,$cs,$utf8)
$p=Join-Path $CadExportRoot 'Cad\Processor.cs'
$s=[IO.File]::ReadAllText($p,$utf8)
$s=One $s 's.FinalDwg=Normalize(final,s.Layout,v,Say,!j.Model);' 's.FinalDwg=Normalize(final,s.Layout,v,Say,!j.Model);if(!j.Model)PrepareEditableLayoutFile(s.FinalDwg,s.Layout,v,Say);'
$s=One $s 'expectedViewports.AddRange(parts.SelectMany(x=>x.ViewportStates));InDb(target,()=>LayoutManager.Current.CurrentLayout="Model");' 'ExpandNativeLayoutMerge(target,parts,say);expectedViewports.AddRange(parts.SelectMany(x=>x.ViewportStates));InDb(target,()=>LayoutManager.Current.CurrentLayout="Model");'
[IO.File]::WriteAllText($p,$s,$utf8)
$m=Join-Path $CadExportRoot 'Cad\ModelMerge.cs'
$s=[IO.File]::ReadAllText($m,$utf8)
$a=$s.IndexOf('  static void VerifyModelIsolation(Database db){')
$b=$s.IndexOf('  static bool IsTop2D(', $a)
if($a -lt 0 -or $b -le $a){throw 'Layout isolation source anchor missing'}
$s=$s.Substring(0,$a)+'  static void VerifyModelIsolation(Database db){VerifyNativeLayoutIsolation(db);}'+[Environment]::NewLine+$s.Substring($b)
$s=One $s 'Normalize(aDwg,layoutTests[0].Layout,DwgVersion.AC1032);' 'Normalize(aDwg,layoutTests[0].Layout,DwgVersion.AC1032);PrepareEditableLayoutFile(aDwg,layoutTests[0].Layout,DwgVersion.AC1032,report);NativeABDimProbe(report);'
$s=One $s 'if(mode=="B"||mode=="ALL"){CheckPersistedViewportFlagsParser();' 'if(mode=="B"||mode=="ALL"){if(mode=="B")NativeABDimProbe(report);CheckPersistedViewportFlagsParser();'
# The real B preflight uses the unchanged Merge/Layout lifecycle and now
# verifies direct entity isolation after reopen instead of wrapper extents.
[IO.File]::WriteAllText($m,$s,$utf8)
Write-Host 'V2.7.15 A/B: native editable model, preserve layout/viewport scale, reuse paper DIM normalization and verify per-sheet layer isolation.'
