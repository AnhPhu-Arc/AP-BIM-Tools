param(
 [ValidateSet('Menu','Stage','Status','Activate','Rollback','Recover')][string]$Action='Menu',
 [ValidateSet('AutoCAD','Revit')][string]$HostName='AutoCAD',
 [string]$Version=''
)
$ErrorActionPreference='Stop'
$root=Join-Path $env:LOCALAPPDATA 'AP-STR\LiveUpdate'
$bundle=Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins\AP_STR_XClipCleaner.bundle'
$addin=Join-Path $env:APPDATA 'Autodesk\Revit\Addins'
$utf8=New-Object System.Text.UTF8Encoding($false)
function Ensure-Directory($p){[void][IO.Directory]::CreateDirectory($p)}
function Hash($p){(Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash}
function Ver($v){if($v -notmatch '^\d{1,3}\.\d{1,3}\.\d{1,3}$'){throw 'Invalid version'}}
function Atomic($p,[byte[]]$bytes){
 Ensure-Directory (Split-Path $p)
 $tmp=$p+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
 try{[IO.File]::WriteAllBytes($tmp,$bytes);if([IO.File]::Exists($p)){$bak=$tmp+'.bak';[IO.File]::Replace($tmp,$p,$bak);[IO.File]::Delete($bak)}else{[IO.File]::Move($tmp,$p)}}finally{if([IO.File]::Exists($tmp)){[IO.File]::Delete($tmp)}}
}
function Save-Json($p,$o){Atomic $p ($utf8.GetBytes(($o|ConvertTo-Json -Depth 12)))}
function Load-Json($p){Get-Content -LiteralPath $p -Raw|ConvertFrom-Json}
function Idle($kind){
 $names=if($kind -eq 'AutoCAD'){@('acad','acadlt','accoreconsole')}else{@('Revit')}
 if(Get-Process -Name $names -ErrorAction SilentlyContinue){throw "$kind running. Stage is permitted; activate/rollback after this host exits."}
}
function Expected {
 'CAD/PackageContents.xml'
 foreach($y in 2021..2027){"CAD/$y/AP.Str.XClip.dll"}
 foreach($y in 2023..2027){"RVT/$y/AP.Str.SmartImport.dll";"RVT/$y/AP_STR_SmartImport.addin"}
}
function Verify($base,$m){
 Ver $m.Version
 $expected=@(Expected);$actual=@($m.Files|ForEach-Object{$_.Path})
 if($actual.Count -ne 18 -or @($actual|Sort-Object -Unique).Count -ne 18 -or @(Compare-Object ($expected|Sort-Object) ($actual|Sort-Object)).Count){throw 'Unexpected payload inventory'}
 foreach($f in $m.Files){
  if($f.SHA256 -notmatch '^[0-9a-fA-F]{64}$'){throw 'Invalid hash'}
  $p=Join-Path $base $f.Path
  if((Hash $p) -ne $f.SHA256){throw "Hash mismatch: $p"}
  if($p.EndsWith('.dll') -and [Diagnostics.FileVersionInfo]::GetVersionInfo($p).FileVersion -notin @($m.Version,($m.Version+'.0'))){throw "DLL version mismatch: $p"}
 }
}
function Dll-Path($v,$p){
 if($p -match '^CAD/(\d{4})/AP\.Str\.XClip\.dll$'){return (Join-Path $bundle "Contents\Versions\$v\$($Matches[1])\AP.Str.XClip.dll")}
 if($p -match '^RVT/(\d{4})/AP\.Str\.SmartImport\.dll$'){return (Join-Path $addin "$($Matches[1])\APSTRVersions\$v\AP.Str.SmartImport.dll")}
 throw 'Invalid DLL path'
}
function Immutable($src,$dst,$sha){
 if(Test-Path -LiteralPath $dst){if((Hash $dst) -ne $sha){throw "Version collision: $dst"};return}
 Ensure-Directory (Split-Path $dst)
 $tmp=$dst+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
 try{[IO.File]::Copy($src,$tmp);if((Hash $tmp) -ne $sha){throw 'Copy verification failed'};[IO.File]::Move($tmp,$dst)}finally{if(Test-Path -LiteralPath $tmp){Remove-Item -LiteralPath $tmp -Force}}
}
function Stage {
 $src=Join-Path $PSScriptRoot 'payload';$m=Load-Json (Join-Path $src 'payload.json');Verify $src $m
 $v=$m.Version;$base=Join-Path $root "Versions\$v"
 foreach($f in $m.Files){Immutable (Join-Path $src $f.Path) (Join-Path $base $f.Path) $f.SHA256}
 Immutable (Join-Path $src 'payload.json') (Join-Path $base 'payload.json') (Hash (Join-Path $src 'payload.json'))
 Verify $base $m
 foreach($f in $m.Files|Where-Object{$_.Path.EndsWith('.dll')}){Immutable (Join-Path $base $f.Path) (Dll-Path $v $f.Path) $f.SHA256}
 Save-Json (Join-Path $base 'ready.json') @{Version=$v}
 Write-Host "STAGED $v. Existing DLLs and loader manifests unchanged." -ForegroundColor Green
}
function Paths($kind){
 if($kind -eq 'AutoCAD'){return (Join-Path $bundle 'PackageContents.xml')}
 2023..2027|ForEach-Object{Join-Path $addin "$_\AP_STR_SmartImport.addin"}
}
function State($kind){Join-Path $root "$kind.state.json"}
function Journal($kind){Join-Path $root "$kind.pending.json"}
function Xml-Bytes($x){
 $ms=New-Object IO.MemoryStream
 try{$settings=New-Object Xml.XmlWriterSettings;$settings.Encoding=$utf8;$settings.Indent=$true;$writer=[Xml.XmlWriter]::Create($ms,$settings);try{$x.Save($writer)}finally{$writer.Dispose()};return ,$ms.ToArray()}finally{$ms.Dispose()}
}
function New-Manifests($kind,$v){
 Ver $v;$base=Join-Path $root "Versions\$v";$m=Load-Json (Join-Path $base 'payload.json')
 if($m.Version -ne $v -or !(Test-Path (Join-Path $base 'ready.json'))){throw 'Version not fully staged'}
 Verify $base $m
 foreach($f in $m.Files|Where-Object{$_.Path.EndsWith('.dll')}){if((Hash (Dll-Path $v $f.Path)) -ne $f.SHA256){throw "Installed payload mismatch: $($f.Path)"}}
 if($kind -eq 'AutoCAD'){
  [xml]$x=Get-Content -LiteralPath (Join-Path $base 'CAD/PackageContents.xml') -Raw
  $nodes=@($x.SelectNodes('/ApplicationPackage/Components/ComponentEntry'))
  if($nodes.Count -ne 7){throw 'Invalid CAD component count'}
  foreach($n in $nodes){if($n.ModuleName -notmatch '^\./Contents/(202[1-7])/AP\.Str\.XClip\.dll$'){throw 'Unexpected CAD module'};$y=$Matches[1];$n.SetAttribute('ModuleName',"./Contents/Versions/$v/$y/AP.Str.XClip.dll")}
  return @{Path=(Paths $kind);Exists=$true;Bytes=[Convert]::ToBase64String((Xml-Bytes $x))}
 }
 foreach($y in 2023..2027){
  [xml]$x=Get-Content -LiteralPath (Join-Path $base "RVT/$y/AP_STR_SmartImport.addin") -Raw
  $n=$x.SelectSingleNode('/RevitAddIns/AddIn/Assembly')
  if(!$n -or $n.InnerText -ne 'AP.Str.SmartImport.dll'){throw 'Unexpected Revit assembly'}
  $n.InnerText=Dll-Path $v "RVT/$y/AP.Str.SmartImport.dll"
  @{Path=(Join-Path $addin "$y\AP_STR_SmartImport.addin");Exists=$true;Bytes=[Convert]::ToBase64String((Xml-Bytes $x))}
 }
}
function Snapshot($kind){
 foreach($p in (Paths $kind)){
  $exists=[IO.File]::Exists($p);$bytes=if($exists){[Convert]::ToBase64String([IO.File]::ReadAllBytes($p))}else{''}
  @{Path=$p;Exists=$exists;Bytes=$bytes}
 }
}
function Restore($kind,$files){
 $allowed=@(Paths $kind)
 foreach($f in $files){
  if($f.Path -notin $allowed){throw 'Unexpected journal path'}
  if($f.Exists){Atomic $f.Path ([Convert]::FromBase64String($f.Bytes))}
  elseif([IO.File]::Exists($f.Path)){[IO.File]::Delete($f.Path)}
 }
}
function Recover($kind){
 Idle $kind;$jp=Journal $kind
 if(!(Test-Path $jp)){Write-Host 'No interrupted switch.';return}
 $j=Load-Json $jp;Restore $kind $j.Before
 if($j.StateExisted){Atomic (State $kind) ([Convert]::FromBase64String($j.StateBytes))}
 elseif(Test-Path (State $kind)){Remove-Item -LiteralPath (State $kind) -Force}
 Remove-Item -LiteralPath $jp -Force
}
function Switch-Host($kind,$files,$label){
 Idle $kind;$jp=Journal $kind;$sp=State $kind
 if(Test-Path $jp){throw 'Interrupted switch: run Recover first'}
 $before=@(Snapshot $kind);$exists=Test-Path $sp
 $stateBytes=if($exists){[Convert]::ToBase64String([IO.File]::ReadAllBytes($sp))}else{''}
 $prior=if($exists){(Load-Json $sp).Active}else{'Legacy / untracked'}
 Save-Json $jp @{Before=$before;StateExisted=$exists;StateBytes=$stateBytes}
 try{
  Idle $kind;Restore $kind $files
  foreach($f in $files){
   if($f.Exists -and (![IO.File]::Exists($f.Path) -or [Convert]::ToBase64String([IO.File]::ReadAllBytes($f.Path)) -ne $f.Bytes)){throw 'Manifest verification failed'}
   if(!$f.Exists -and [IO.File]::Exists($f.Path)){throw 'Manifest removal failed'}
  }
  Save-Json $sp @{Active=$label;Previous=$prior;PreviousFiles=$before}
  Remove-Item -LiteralPath $jp -Force
  Write-Host "$kind selected $label; effective on next launch." -ForegroundColor Green
 }catch{$problem=$_;try{Recover $kind}catch{Write-Warning "Recovery pending: $_"};throw $problem}
}
function Activate($kind,$v){Idle $kind;Switch-Host $kind @(New-Manifests $kind $v) $v}
function Rollback($kind){Idle $kind;$s=Load-Json (State $kind);Switch-Host $kind @($s.PreviousFiles) $s.Previous}
function Status{
 foreach($kind in @('AutoCAD','Revit')){
  $selected=if(Test-Path (State $kind)){(Load-Json (State $kind)).Active}else{'Legacy / untracked'}
  $running=try{Idle $kind;$false}catch{$true}
  Write-Host "$kind : selected=$selected ; running=$running ; recovery pending=$(Test-Path (Journal $kind))"
 }
 $versions=Join-Path $root 'Versions'
 if(Test-Path $versions){Get-ChildItem $versions -Directory|Where-Object{Test-Path (Join-Path $_.FullName 'ready.json')}|ForEach-Object{Write-Host "Staged: $($_.Name)"}}
 Write-Host 'Selected version is not necessarily the DLL loaded in a running host.'
}
Ensure-Directory $root
$lock=[IO.File]::Open((Join-Path $root 'update.lock'),'OpenOrCreate','ReadWrite','None')
try{
 switch($Action){
  'Stage'{Stage}
  'Status'{Status}
  'Activate'{Activate $HostName $Version}
  'Rollback'{Rollback $HostName}
  'Recover'{Recover $HostName}
  'Menu'{do{
   Status
   Write-Host '1 Stage package | 2 Activate | 3 Rollback | 4 Recover | Q Quit'
   $choice=Read-Host 'Choose'
   try{
    if($choice -eq '1'){Stage}
    elseif($choice -in @('2','3','4')){
     $kind=Read-Host 'AutoCAD or Revit';if($kind -notin @('AutoCAD','Revit')){throw 'Invalid host'}
     if($choice -eq '2'){Activate $kind (Read-Host 'Version')}
     elseif($choice -eq '3'){Rollback $kind}else{Recover $kind}
    }
   }catch{Write-Warning $_.Exception.Message}
  }while($choice -ne 'Q')}
 }
}finally{$lock.Dispose()}
