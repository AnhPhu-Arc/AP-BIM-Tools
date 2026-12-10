# Stage a complete multi-host 2.7.12 candidate. No live-host test is claimed.
$ErrorActionPreference='Stop'
$root=(Get-Location).Path
$work=Join-Path $env:RUNNER_TEMP 'ap268-build'
$module=Join-Path $work 'CADExport'
$compat=Join-Path $root 'output\compatibility'
$stage=Join-Path $work 'multihost-stage'
if(Test-Path $stage){Remove-Item $stage -Recurse -Force}
New-Item -ItemType Directory -Path $stage -Force|Out-Null
function Need($path){if(!(Test-Path -LiteralPath $path)){throw "Missing: $path"};return (Resolve-Path -LiteralPath $path).Path}
function Copy-Exact($src,$dest,$names){
 New-Item -ItemType Directory -Force -Path $dest|Out-Null
 foreach($n in $names){Copy-Item -LiteralPath (Need (Join-Path $src $n)) -Destination $dest -Force}
}
function Copy-Optional($src,$dest,$names){
 foreach($n in $names){$p=Join-Path $src $n;if(Test-Path -LiteralPath $p -PathType Leaf){Copy-Item -LiteralPath $p -Destination $dest -Force}}
}
$utf8=New-Object System.Text.UTF8Encoding($true,$true)
$cmd=Need (Join-Path $module 'Revit\Command.cs')
$s=[IO.File]::ReadAllText($cmd,$utf8)
$s=$s.Replace('V2.6.8 | CAD EXPORT | REVIT 2024 | BETA','V2.7.12 | CAD EXPORT | REVIT '+ '"+doc.Application.VersionNumber+"' +' | RC')
$anchor='string loader=Path.Combine(appRoot,"AP.CSE.Headless.bundle","Contents","CadSheetExport.HeadlessLoader.dll");'
if(([regex]::Matches($s,[regex]::Escape($anchor))).Count -ne 1){throw 'Headless path anchor changed'}
# 2026 has two runtime generations. Select the isolated .NET 10 bundle only
# when the actual AutoCAD installation explicitly declares that runtime.
$replacement=@'
if(year=="2026"){
 string folder=Path.GetDirectoryName(exe);
 var configs=new[]{Path.Combine(folder,"accoreconsole.runtimeconfig.json"),Path.Combine(folder,"acad.runtimeconfig.json")};
 foreach(string cfg in configs){
  if(!File.Exists(cfg))continue;
  string json=File.ReadAllText(cfg);
  if(System.Text.RegularExpressions.Regex.IsMatch(json,@"(?i)""version""\s*:\s*""10\.")){
   appRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"AP-BIM Tools","CAD Engine",year,"HeadlessApp-net10");
   break;
  }
 }
}
string loader=Path.Combine(appRoot,"AP.CSE.Headless.bundle","Contents","CadSheetExport.HeadlessLoader.dll");
'@
$s=$s.Replace($anchor,$replacement)
# Preserve original host selector, but only offer an installation with the Core Console.
$s=$s.Replace('if(ValidHost(exe,year)){hosts.Add(exe);','if(ValidHost(exe,year)&&File.Exists(Path.Combine(Path.GetDirectoryName(exe),"accoreconsole.exe"))){hosts.Add(exe);')
[IO.File]::WriteAllText($cmd,$s,$utf8)
# Rebuild candidates after the version/host dispatch update. Existing compatibility
# script validates all compile outputs; leave them private to this runner.
& (Join-Path $root '.ci\cad-export-multihost-qualification.ps1') -KeepCandidates
$revBase=Join-Path $root 'source\AP.BimTools\bin\publish'
$manifest=Need (Join-Path $revBase '2024\zzz.AP.BimTools.CadExport.addin')
foreach($y in 2023..2027){
 $dst=Join-Path $stage "Revit\$y"
 Copy-Exact (Join-Path $compat "Revit\$y") (Join-Path $dst 'AP.CadExport') @('CadSheetExport.Revit.dll')
 Copy-Optional (Join-Path $compat "Revit\$y") (Join-Path $dst 'AP.CadExport') @('CadSheetExport.Revit.deps.json','CadSheetExport.Revit.dll.config')
 Copy-Item -LiteralPath $manifest -Destination $dst
}
$cadBase=Need (Join-Path $root '_cse_msi\ApplicationPlugins\CADSheetExport.2021.bundle')
$headBase=Need (Join-Path $root '_cse_msi\HeadlessApp\AP.CSE.Headless.bundle')
$interop=Join-Path $work 'interop'
$series=@('24.0','24.1','24.2','24.3','25.0','25.1','26.0')
function Make-Package($template,$dest,$year,$release,$headless){
 [xml]$xml=Get-Content -LiteralPath (Join-Path $template 'PackageContents.xml') -Raw
 $pkg=$xml.DocumentElement
 $pkg.SetAttribute('AppVersion','2.7.12')
 $pkg.SetAttribute('ProductCode','{'+[guid]::NewGuid().ToString().ToUpperInvariant()+'}')
 $pkg.SetAttribute('Name',$(if($headless){"AP CAD Headless $year"}else{"AP CAD Export $year"}))
 $pkg.SetAttribute('Description','AP CAD Export 2.7.12 runtime candidate')
 foreach($n in $xml.SelectNodes('//RuntimeRequirements')){
  $n.SetAttribute('SeriesMin',"R$release");$n.SetAttribute('SeriesMax',"R$release")
 }
 $xml.Save((Join-Path $dest 'PackageContents.xml'))
}
function Stage-Head($year,$runtime,$release,$slot){
 $dest=Join-Path $stage "Headless\$year\$slot\AP.CSE.Headless.bundle"
 $contents=Join-Path $dest 'Contents'
 if($year -le 2024){
  Copy-Exact (Join-Path $headBase 'Contents') $contents @('CadSheetExport.HeadlessEngine.dll','CadSheetExport.HeadlessLoader.dll','CadSso.dll','AxDbInterop.dll','AcadActiveXInterop.dll')
 }else{
  $base=Join-Path $compat "CAD\$runtime"
  Copy-Exact (Join-Path $base 'Headless') $contents @('CadSheetExport.HeadlessEngine.dll')
  Copy-Exact (Join-Path $base 'Loader') $contents @('CadSheetExport.HeadlessLoader.dll')
  Copy-Exact $interop $contents @('CadSso.dll','AxDbInterop.dll','AcadActiveXInterop.dll')
  Copy-Optional (Join-Path $base 'Headless') $contents @('CadSheetExport.HeadlessEngine.deps.json')
  Copy-Optional (Join-Path $base 'Loader') $contents @('CadSheetExport.HeadlessLoader.deps.json')
 }
 Make-Package $headBase $dest $year $release $true
}
foreach($y in 2021..2027){
 $release=$series[$y-2021]
 $dest=Join-Path $stage "Desktop\CADSheetExport.$y.bundle"
 $contents=Join-Path $dest 'Contents'
 $runtime=switch($y){2025{'2025'} 2026{'2026-net8'} 2027{'2027'} default{'2021'}}
 if($y -le 2024){
  Copy-Exact (Join-Path $cadBase 'Contents') $contents @('CadSheetExport.AutoCAD.dll','CadSso.dll','AxDbInterop.dll','AcadActiveXInterop.dll')
 }else{
  $base=Join-Path $compat "CAD\$runtime\Desktop"
  Copy-Exact $base $contents @('CadSheetExport.AutoCAD.dll')
  Copy-Exact $interop $contents @('CadSso.dll','AxDbInterop.dll','AcadActiveXInterop.dll')
  Copy-Optional $base $contents @('CadSheetExport.AutoCAD.deps.json')
 }
 Make-Package $cadBase $dest $y $release $false
 "$y"|Set-Content -LiteralPath (Join-Path $dest 'host.txt') -Encoding ASCII
 Stage-Head $y $runtime $release 'HeadlessApp'
 if($y -eq 2026){Stage-Head $y '2026-net10' $release 'HeadlessApp-net10'}
}
# Keep both editions' CAD payload byte-identical. Baseline COM interface reuse
# and 2026 dispatch still need a licensed host acceptance test; never call FINAL.
$stage|Set-Content -LiteralPath (Join-Path $work 'multihost-stage.txt') -Encoding UTF8
Write-Host "Staged 5 Revit manifests, 7 desktop bundles, 8 headless bundles (candidate): $stage"
