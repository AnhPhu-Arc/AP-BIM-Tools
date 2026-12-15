param([string]$Version='1.17.0')
$ErrorActionPreference='Stop'
$report=Get-Content -LiteralPath ('ap-str-build/MSI_OUTPUT/AP_STR_V{0}_FULL_x64.msi.json' -f $Version) -Raw|ConvertFrom-Json
if($report.Coverage -ne 'FULL' -or $report.Targets.Count -ne 12){throw 'Full target matrix required'}
$stages=@(Get-ChildItem 'ap-str-build/msi-build' -Directory -Recurse|Where-Object{$_.Name -eq 'stage' -and (Test-Path (Join-Path $_.FullName 'Autodesk\ApplicationPlugins\AP_STR_XClipCleaner.bundle\PackageContents.xml'))})
if($stages.Count -ne 1){throw "Expected one build stage, got $($stages.Count)"}
$stage=$stages[0].FullName;$out=Join-Path $PWD ('AP_STR_V{0}_LIVE_UPDATE' -f $Version);$payload=Join-Path $out 'payload'
New-Item $payload -ItemType Directory -Force|Out-Null
function Copy-Payload($source,$relative){
 $dst=Join-Path $payload $relative
 New-Item (Split-Path $dst) -ItemType Directory -Force|Out-Null
 Copy-Item -LiteralPath $source -Destination $dst
}
$cad=Join-Path $stage 'Autodesk\ApplicationPlugins\AP_STR_XClipCleaner.bundle'
Copy-Payload (Join-Path $cad 'PackageContents.xml') 'CAD/PackageContents.xml'
foreach($t in $report.Targets){
 if($t.Kind -eq 'AutoCAD'){$source=Join-Path $cad "Contents\$($t.Year)\AP.Str.XClip.dll";$rel="CAD/$($t.Year)/AP.Str.XClip.dll"}
 else{
  $folder=Join-Path $stage "Autodesk\Revit\Addins\$($t.Year)"
  $source=Join-Path $folder 'AP.Str.SmartImport.dll';$rel="RVT/$($t.Year)/AP.Str.SmartImport.dll"
  Copy-Payload (Join-Path $folder 'AP_STR_SmartImport.addin') "RVT/$($t.Year)/AP_STR_SmartImport.addin"
 }
 if((Get-FileHash -LiteralPath $source).Hash -ne $t.SHA256){throw "Build hash mismatch: $rel"}
 Copy-Payload $source $rel
}
$prefix=$payload.TrimEnd('\')+'\'
$files=@(Get-ChildItem $payload -File -Recurse|Sort-Object FullName|ForEach-Object{@{Path=$_.FullName.Substring($prefix.Length).Replace('\','/');SHA256=(Get-FileHash $_.FullName).Hash}})
if($files.Count -ne 18){throw 'Unexpected inventory'}
@{Version=$Version;Files=$files}|ConvertTo-Json -Depth 5|Set-Content -LiteralPath (Join-Path $payload 'payload.json') -Encoding UTF8
foreach($f in @('AP_Update.ps1','README_LIVE_UPDATE.txt','OPEN_UPDATE_CENTER.cmd')){Copy-Item (Join-Path $PSScriptRoot $f) $out}
