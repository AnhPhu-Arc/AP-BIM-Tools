param([string]$Version='1.17.0')
$ErrorActionPreference='Stop'
$up=Join-Path $PWD ('AP_STR_V{0}_LIVE_UPDATE/AP_Update.ps1' -f $Version)
$oa=$env:APPDATA;$ol=$env:LOCALAPPDATA
$sandbox=Join-Path $env:RUNNER_TEMP ('APX-LIVE-'+[guid]::NewGuid().ToString('N'))
try{
 $env:APPDATA=Join-Path $sandbox 'Roaming';$env:LOCALAPPDATA=Join-Path $sandbox 'Local'
 $b=Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins\AP_STR_XClipCleaner.bundle'
 $manifest=Join-Path $b 'PackageContents.xml';$dll=Join-Path $b 'Contents\2021\AP.Str.XClip.dll'
 New-Item (Split-Path $dll) -ItemType Directory -Force|Out-Null
 [IO.File]::WriteAllText($manifest,'legacy manifest');[IO.File]::WriteAllBytes($dll,[byte[]](1,2,3,4))
 $mh=(Get-FileHash $manifest).Hash;$dh=(Get-FileHash $dll).Hash
 $pref=Join-Path $env:LOCALAPPDATA 'AP-STR\SmartImport\Preferences.xml'
 New-Item (Split-Path $pref) -ItemType Directory -Force|Out-Null
 [IO.File]::WriteAllText($pref,'preserve');$ph=(Get-FileHash $pref).Hash
 $locked=[IO.File]::Open($dll,'Open','Read','Read')
 try{
  & $up -Action Stage
  & $up -Action Stage
  if((Get-FileHash $manifest).Hash -ne $mh -or (Get-FileHash $dll).Hash -ne $dh){throw 'Legacy files changed'}
 }finally{$locked.Dispose()}
 & $up -Action Activate -HostName AutoCAD -Version $Version
 [xml]$x=Get-Content $manifest -Raw
 foreach($n in $x.SelectNodes('//ComponentEntry')){if($n.ModuleName -notlike "./Contents/Versions/$Version/*"){throw 'CAD manifest switch failed'}}
 & $up -Action Rollback -HostName AutoCAD
 if((Get-FileHash $manifest).Hash -ne $mh){throw 'CAD rollback failed'}
 & $up -Action Activate -HostName Revit -Version $Version
 foreach($y in 2023..2027){
  $p=Join-Path $env:APPDATA "Autodesk\Revit\Addins\$y\AP_STR_SmartImport.addin"
  [xml]$x=Get-Content $p -Raw
  if(!(Test-Path -LiteralPath $x.RevitAddIns.AddIn.Assembly)){throw 'Revit assembly target missing'}
 }
 & $up -Action Rollback -HostName Revit
 foreach($y in 2023..2027){if(Test-Path (Join-Path $env:APPDATA "Autodesk\Revit\Addins\$y\AP_STR_SmartImport.addin")){throw 'Revit rollback failed'}}
 if((Get-FileHash $pref).Hash -ne $ph){throw 'Preferences changed'}
 [IO.File]::AppendAllText((Join-Path $b "Contents\Versions\$Version\2021\AP.Str.XClip.dll"),'tamper')
 $rejected=$false;try{& $up -Action Activate -HostName AutoCAD -Version $Version}catch{$rejected=$true}
 if(!$rejected -or (Get-FileHash $manifest).Hash -ne $mh){throw 'Tamper check failed'}
 Write-Host 'PASS: locked legacy DLL staging, repeat stage, per-host activation, rollback, preferences, tamper rejection. No actual Autodesk host test.'
}finally{$env:APPDATA=$oa;$env:LOCALAPPDATA=$ol;if(Test-Path $sandbox){Remove-Item $sandbox -Recurse -Force}}
