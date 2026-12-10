# Build standalone edition from the exact V2.7.14 staging tree.
# Run AFTER v268-build-qualification.ps1 in the same Windows CI job.
$ErrorActionPreference = 'Stop'
$root = (Get-Location).Path
$version = '2.7.14'
$work = Join-Path $env:RUNNER_TEMP 'ap268-build'
$wix = Join-Path $work 'wix\wix.exe'
$stage=Join-Path $work 'multihost-stage'
function Need($p) { if(!(Test-Path -LiteralPath $p)){throw "Missing: $p"} }
foreach($p in @($wix,$stage)){Need $p}
$ns='http://wixtoolset.org/schemas/v4/wxs'
$doc=New-Object System.Xml.XmlDocument
function Node($parent,[string]$name,[hashtable]$attrs) {
  $e=$doc.CreateElement($name,$ns)
  foreach($key in $attrs.Keys){$e.SetAttribute($key,[string]$attrs[$key])}
  [void]$parent.AppendChild($e)
  return ,$e
}
function Id([string]$prefix,[string]$key) {
  $sha=[Security.Cryptography.SHA256]::Create()
  try{$hex=([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($key.ToLowerInvariant())))).Replace('-','');return $prefix+$hex.Substring(0,30)}finally{$sha.Dispose()}
}
$script:expected=@()
$script:components=@()
$top=Node $doc 'Wix' @{}
# Shared product family with full MSI; standalone replaces a same-version full install.
# Switch editions only after closing Autodesk applications and uninstalling previous edition.
$pkg=Node $top 'Package' @{Name='AP CAD Export 2.7.14 RC';Manufacturer='AP BIM Tools';Version=$version;UpgradeCode='39A83E67-0A17-48A0-B328-68386F8CE19B';Scope='perMachine'}
$null=Node $pkg 'MajorUpgrade' @{AllowSameVersionUpgrades='yes';IgnoreLanguage='yes';MigrateFeatures='no';Schedule='afterInstallInitialize';DowngradeErrorMessage='A newer AP BIM Tools edition is installed. Uninstall it before switching editions.'}
$null=Node $pkg 'MediaTemplate' @{EmbedCab='yes'}
function New-PayloadDir($parent,[string]$name,[string]$key){return ,(Node $parent 'Directory' @{Id=(Id 'D' $key);Name=$name})}
function PutFile($parent,[string]$source,[string]$key){
  $file=Get-Item -LiteralPath $source
  if($file.Name -match '^(AP\.BimTools|RevitAPI(UI)?|acmgd|acdbmgd|accoremgd|AcSmComponents)\.dll$'){throw "Disallowed standalone payload: $($file.Name)"}
  $cid=Id 'C' $key
  $component=Node $parent 'Component' @{Id=$cid;Guid='*';Bitness='always64'}
  $null=Node $component 'File' @{Id=(Id 'F' $key);Source=$file.FullName;Name=$file.Name;KeyPath='yes'}
  $script:components+= $cid
  $script:expected+= [pscustomobject]@{Name=$file.Name;Hash=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash;Path=$key}
}
function PutTree($parent,[string]$source,[string]$key){
  Need $source
  foreach($f in Get-ChildItem -LiteralPath $source -File){PutFile $parent $f.FullName ($key+'/'+$f.Name)}
  foreach($d in Get-ChildItem -LiteralPath $source -Directory){$k=$key+'/'+$d.Name;$child=New-PayloadDir $parent $d.Name $k;PutTree $child $d.FullName $k}
}
$common=Node $pkg 'StandardDirectory' @{Id='CommonAppDataFolder'}
$autodesk=New-PayloadDir $common 'Autodesk' 'ProgramData/Autodesk'
$revit=New-PayloadDir $autodesk 'Revit' 'ProgramData/Autodesk/Revit'
$addins=New-PayloadDir $revit 'Addins' 'ProgramData/Autodesk/Revit/Addins'
foreach($y in 2023..2027){
 $key="ProgramData/Autodesk/Revit/Addins/$y"
 $rd=New-PayloadDir $addins "$y" $key
 PutTree $rd (Join-Path $stage "Revit\$y") $key
}
# Exact known AP manifest names; never delete a user DLL/data directory.
$roam=Node $pkg 'StandardDirectory' @{Id='AppDataFolder'}
$legacyAutodesk=Node $roam 'Directory' @{Id='ApLegacyAutodesk';Name='Autodesk'}
$legacyRevit=Node $legacyAutodesk 'Directory' @{Id='ApLegacyRevit';Name='Revit'}
$legacyAddins=Node $legacyRevit 'Directory' @{Id='ApLegacyAddins';Name='Addins'}
foreach($y in 2023..2027){
 $userDir=Node $legacyAddins 'Directory' @{Id="ApLegacyYear$y";Name="$y"}
 $id=Id 'C' "ProgramData/Autodesk/Revit/Addins/$y/zzz.AP.BimTools.CadExport.addin"
 $matches=@($doc.GetElementsByTagName('Component',$ns)|Where-Object {$_.GetAttribute('Id') -eq $id})
 if($matches.Count -ne 1){throw "Missing standalone CAD manifest component for $y"}
 $component=$matches[0]
 $null=Node $component 'RemoveFile' @{Id="ApLegacyUserFull$y";Name='AP.BimTools.addin';Directory=$userDir.GetAttribute('Id');On='install'}
 $null=Node $component 'RemoveFile' @{Id="ApLegacyUserCad$y";Name='zzz.AP.BimTools.CadExport.addin';Directory=$userDir.GetAttribute('Id');On='install'}
 $null=Node $component 'RemoveFile' @{Id="ApLegacyMachineFull$y";Name='AP.BimTools.addin';On='install'}
}
$plugins=New-PayloadDir $autodesk 'ApplicationPlugins' 'ProgramData/Autodesk/ApplicationPlugins'
foreach($y in 2021..2027){
 $name="CADSheetExport.$y.bundle"
 $key="ProgramData/Autodesk/ApplicationPlugins/$name"
 $cd=New-PayloadDir $plugins $name $key
 PutTree $cd (Join-Path $stage "Desktop\$name") $key
}
$pf=Node $pkg 'StandardDirectory' @{Id='ProgramFiles64Folder'}
$ap=New-PayloadDir $pf 'AP-BIM Tools' 'ProgramFiles/AP-BIM Tools'
$engine=New-PayloadDir $ap 'CAD Engine' 'ProgramFiles/AP-BIM Tools/CAD Engine'
PutTree $engine (Join-Path $stage 'Headless') 'ProgramFiles/AP-BIM Tools/CAD Engine'
$feature=Node $pkg 'Feature' @{Id='CadExportOnly';Title='CAD Export';Level='1'}
foreach($id in $script:components){$null=Node $feature 'ComponentRef' @{Id=$id}}
$wxs=Join-Path $work 'AP-CAD-Export-2714-Standalone.wxs'
$doc.Save($wxs)
$out=Join-Path $root 'output\AP-CAD-Export-2.7.14-Standalone-RC.msi'
& $wix build -arch x64 -o $out $wxs
if($LASTEXITCODE -ne 0){throw 'Standalone WiX build failed'}
Need $out
# Verify embedded cabinet contents through administrative extraction.
$extract=Join-Path $work 'standalone-2714-admin-extract'
New-Item -ItemType Directory -Path $extract -Force|Out-Null
$p=Start-Process msiexec.exe -ArgumentList @('/a',('"'+$out+'"'),'/qn',('TARGETDIR="'+$extract+'"'),'/norestart') -PassThru -Wait
if($p.ExitCode -ne 0){throw "Standalone MSI extraction failed: $($p.ExitCode)"}
$actual=@(Get-ChildItem -LiteralPath $extract -Recurse -File|Where-Object {$_.Extension -ne '.msi'}|ForEach-Object {[pscustomobject]@{Name=$_.Name;Hash=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}})
$expectedKeys=@($script:expected|ForEach-Object {$_.Name+'|'+$_.Hash}|Sort-Object)
$actualKeys=@($actual|ForEach-Object {$_.Name+'|'+$_.Hash}|Sort-Object)
if(Compare-Object $expectedKeys $actualKeys){throw 'Standalone MSI payload differs from V2.7.14 staging files'}
if(@($actual|Where-Object {$_.Name -like '*.addin'}).Count -ne 5){throw 'Standalone must have exactly five Revit manifests, one per year'}
$script:expected|Export-Csv -NoTypeInformation -Encoding UTF8 (Join-Path $root 'output\Standalone-2714-Payload.csv')
$hash=(Get-FileHash -LiteralPath $out -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  AP-CAD-Export-2.7.14-Standalone-RC.msi"|Set-Content -Encoding ASCII (Join-Path $root 'output\Standalone-2714-SHA256.txt')
Write-Host "Standalone MSI payload PASS: $out"
'Standalone payload verified; live Revit 2023-2027 / AutoCAD 2021-2027 Ribbon, modes A/B/C, edition switching and uninstall still require testing.'|Out-File -Append -Encoding utf8 $env:GITHUB_STEP_SUMMARY
