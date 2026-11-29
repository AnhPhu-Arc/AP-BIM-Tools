$ErrorActionPreference='Stop'
$root=(Get-Location).Path
$stage=Join-Path $root 'output\stage'
New-Item -ItemType Directory -Force $stage | Out-Null
$manifest=Join-Path $root 'beam-v28\standalone\zzz.AP.BeamRebar.addin'
$project=Join-Path $root 'beam-v28\standalone\AP.BeamRebar.csproj'
$work=Join-Path $env:RUNNER_TEMP 'ap-beam-standalone'
New-Item -ItemType Directory -Force $work | Out-Null
function Invoke-Checked([string]$exe,[string[]]$a){ & $exe @a; if($LASTEXITCODE -ne 0){throw "$exe failed: $LASTEXITCODE"} }
$matrix=@()
foreach($y in 2023..2027){
  $tfm=if($y -le 2024){'net48'}elseif($y -le 2026){'net8.0-windows'}else{'net10.0-windows'}
  $ref=Join-Path $work "refs\$y"
  New-Item -ItemType Directory -Force $ref | Out-Null
  $versions=@{}
  foreach($name in 'RevitAPI','RevitAPIUI'){
    $pkg='nice3point.revit.api.'+$name.ToLowerInvariant()
    $index=Invoke-RestMethod -Uri "https://api.nuget.org/v3-flatcontainer/$pkg/index.json"
    $ver=@($index.versions|Where-Object {$_ -match "^$y\.\d+(\.\d+){0,2}$"}|Sort-Object {[version]$_} -Descending|Select-Object -First 1)[0]
    if(!$ver){throw "No stable reference package for $name $y"}
    $zip=Join-Path $work "$pkg.$ver.zip"
    $folder=Join-Path $work "$pkg.$ver"
    Invoke-WebRequest -UseBasicParsing -Uri "https://api.nuget.org/v3-flatcontainer/$pkg/$ver/$pkg.$ver.nupkg" -OutFile $zip
    Expand-Archive -LiteralPath $zip -DestinationPath $folder -Force
    $dll=@(Get-ChildItem -LiteralPath $folder -Recurse -File -Filter "$name.dll"|Sort-Object FullName|Select-Object -First 1)[0]
    if(!$dll){throw "Missing reference assembly $name $ver"}
    Copy-Item -LiteralPath $dll.FullName -Destination $ref
    $versions[$name]=$ver
  }
  $dest=Join-Path $stage "$y\AP.BeamRebar"
  New-Item -ItemType Directory -Force $dest|Out-Null
  $obj=Join-Path $work "obj\$y"
  Invoke-Checked 'dotnet' @('build',$project,'-c','Release','-o',$dest,"-p:TargetFramework=$tfm","-p:TargetFrameworks=$tfm","-p:RevitYear=$y","-p:RevitPath=$ref","-p:BaseIntermediateOutputPath=$obj\","-p:MSBuildProjectExtensionsPath=$obj\")
  $main=Join-Path $dest 'AP.BeamRebar.dll'
  if(!(Test-Path -LiteralPath $main)){throw "Missing build for $y"}
  if(@(Get-ChildItem -LiteralPath $dest -Recurse -File|Where-Object {$_.Name -match '^(RevitAPI(UI)?|AP\.BimTools|CadSheetExport.*)\.dll$'}).Count){throw "Disallowed standalone payload for $y"}
  Get-ChildItem -LiteralPath $dest -File | Where-Object {$_.Name -notin 'AP.BeamRebar.dll','AP.BeamRebar.deps.json','AP.BeamRebar.dll.config'} | Remove-Item -Force
  Copy-Item -LiteralPath $manifest -Destination (Split-Path $dest)
  $matrix+=[pscustomobject]@{Revit=$y;Framework=$tfm;API=$versions['RevitAPI'];APIUI=$versions['RevitAPIUI'];Compile='PASS';Runtime='NOT TESTED';SHA256=(Get-FileHash -LiteralPath $main).Hash}
}
$matrix|Export-Csv -NoTypeInformation -Encoding UTF8 (Join-Path $root 'output\Beam-Compile-Matrix.csv')
$wixDir=Join-Path $work 'wix'
Invoke-Checked 'dotnet' @('tool','install','wix','--version','7.0.1','--tool-path',$wixDir)
$wix=Join-Path $wixDir 'wix.exe'
Invoke-Checked $wix @('eula','accept','wix7')
$ns='http://wixtoolset.org/schemas/v4/wxs'
$doc=New-Object System.Xml.XmlDocument
function Node($parent,[string]$name,[hashtable]$attrs){
  $e=$doc.CreateElement($name,$ns)
  foreach($k in $attrs.Keys){$e.SetAttribute($k,[string]$attrs[$k])}
  [void]$parent.AppendChild($e)
  return ,$e
}
function Id([string]$prefix,[string]$key){
  $sha=[Security.Cryptography.SHA256]::Create()
  try{return $prefix+([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($key.ToLowerInvariant())))).Replace('-','').Substring(0,30)}finally{$sha.Dispose()}
}
$top=Node $doc 'Wix' @{}
# Unique UpgradeCode: must not upgrade/remove AP BIM Tools Full or CAD Export.
$pkg=Node $top 'Package' @{Name='AP Beam Rebar 1.1.0 DEV02';Manufacturer='AP BIM Tools';Version='1.1.0';UpgradeCode='F52F1FF6-91DE-4E11-9923-772E27A7A4EE';Scope='perMachine'}
$null=Node $pkg 'MajorUpgrade' @{AllowSameVersionUpgrades='yes';Schedule='afterInstallInitialize';DowngradeErrorMessage='A newer AP Beam Rebar is installed.'}
$null=Node $pkg 'MediaTemplate' @{EmbedCab='yes'}
$common=Node $pkg 'StandardDirectory' @{Id='CommonAppDataFolder'}
$autodesk=Node $common 'Directory' @{Id='DAutodesk';Name='Autodesk'}
$revit=Node $autodesk 'Directory' @{Id='DRevit';Name='Revit'}
$addins=Node $revit 'Directory' @{Id='DAddins';Name='Addins'}
$script:expected=@()
$script:components=@()
function PutTree($parent,[string]$src,[string]$key){
 foreach($file in Get-ChildItem -LiteralPath $src -File){
  $k=$key+'/'+$file.Name
  $cid=Id 'C' $k
  $c=Node $parent 'Component' @{Id=$cid;Guid='*';Bitness='always64'}
  $null=Node $c 'File' @{Id=(Id 'F' $k);Source=$file.FullName;Name=$file.Name;KeyPath='yes'}
  $script:components+=$cid
  $script:expected+=[pscustomobject]@{Path=$k;Name=$file.Name;Hash=(Get-FileHash -LiteralPath $file.FullName).Hash}
 }
 foreach($d in Get-ChildItem -LiteralPath $src -Directory){
  $k=$key+'/'+$d.Name
  $child=Node $parent 'Directory' @{Id=(Id 'D' $k);Name=$d.Name}
  PutTree $child $d.FullName $k
 }
}
foreach($y in 2023..2027){
  $key="Autodesk/Revit/Addins/$y"
  $yd=Node $addins 'Directory' @{Id=(Id 'D' $key);Name="$y"}
  PutTree $yd (Join-Path $stage "$y") $key
}
$feature=Node $pkg 'Feature' @{Id='BeamOnly';Title='AP Beam Rebar';Level='1'}
foreach($id in $script:components){$null=Node $feature 'ComponentRef' @{Id=$id}}
$wxs=Join-Path $work 'AP-Beam-Rebar-Standalone.wxs'
$doc.Save($wxs)
$out=Join-Path $root 'output\AP-Beam-Rebar-1.1.0-DEV02-Standalone.msi'
Invoke-Checked $wix @('build','-arch','x64','-o',$out,$wxs)
$extract=Join-Path $work 'admin-extract'
New-Item -ItemType Directory -Force $extract|Out-Null
$p=Start-Process msiexec.exe -ArgumentList @('/a',('"'+$out+'"'),'/qn',('TARGETDIR="'+$extract+'"'),'/norestart') -Wait -PassThru
if($p.ExitCode -ne 0){throw "MSI extraction failed: $($p.ExitCode)"}
$actual=@(Get-ChildItem -LiteralPath $extract -Recurse -File|Where-Object {$_.Extension -ne '.msi'})
$expectedKeys=@($script:expected|ForEach-Object {$_.Name+'|'+$_.Hash}|Sort-Object)
$actualKeys=@($actual|ForEach-Object {$_.Name+'|'+(Get-FileHash -LiteralPath $_.FullName).Hash}|Sort-Object)
if(Compare-Object $expectedKeys $actualKeys){throw 'MSI payload differs from stage'}
foreach($e in $script:expected){
 $suffix=$e.Path.Replace('/','\')
 $found=@($actual|Where-Object {$_.FullName.EndsWith($suffix,[StringComparison]::OrdinalIgnoreCase)})
 if($found.Count -ne 1 -or (Get-FileHash -LiteralPath $found[0].FullName).Hash -ne $e.Hash){throw "MSI path/hash mismatch: $suffix"}
}
$script:expected|Export-Csv -NoTypeInformation -Encoding UTF8 (Join-Path $root 'output\Beam-MSI-Payload.csv')
$hash=(Get-FileHash -LiteralPath $out).Hash.ToLowerInvariant()
"$hash  AP-Beam-Rebar-1.1.0-DEV02-Standalone.msi"|Set-Content -Encoding ASCII (Join-Path $root 'output\Beam-SHA256.txt')
Write-Host "Standalone MSI payload PASS: $out"
'Standalone AP-STR button and payload compiled/verified; Revit startup and coexistence with Full require desktop test.'|Out-File -Append -Encoding utf8 $env:GITHUB_STEP_SUMMARY
