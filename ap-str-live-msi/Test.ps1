$ErrorActionPreference='Stop'
$msi=(Resolve-Path 'live-msi-output/AP_STR_V1.17.1_LIVE_UPDATE_x64.msi').Path
$log=Join-Path $PWD 'live-msi-output/install.log'
$exe=Join-Path $env:LOCALAPPDATA 'AP-STR\LiveMsiPackages\1.17.1\AP_UpdateCenter.exe'
$b=Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins\AP_STR_XClipCleaner.bundle'
$manifest=Join-Path $b 'PackageContents.xml'
$legacy=Join-Path $b 'Contents\2021\AP.Str.XClip.dll'
$state=Join-Path $env:LOCALAPPDATA 'AP-STR\LiveMsiState'
function Msi([string]$mode,[string]$name){
 $p=Start-Process msiexec.exe -ArgumentList @($mode,('"'+$msi+'"'),'/qn','/norestart','/L*v',('"'+(Join-Path $PWD ('live-msi-output/'+$name+'.log'))+'"')) -Wait -PassThru
 if($p.ExitCode -ne 0){throw "MSI failed: $mode $($p.ExitCode)"}
}
function Manager([string[]]$a){& $exe @a;if($LASTEXITCODE -ne 0){throw "Manager failed: $a"}}
function Check-CAD{
 [xml]$x=Get-Content $manifest -Raw
 $nodes=@($x.SelectNodes('//ComponentEntry'))
 if($nodes.Count -ne 7){throw 'CAD component count'}
 foreach($n in $nodes){if($n.ModuleName -notlike './Contents/LiveMsiVersions/1.17.0/*' -or !(Test-Path (Join-Path $b $n.ModuleName))){throw 'CAD loader path failed'}}
}
function Check-Revit{
 foreach($y in 2023..2027){
  $f=Join-Path $env:APPDATA "Autodesk\Revit\Addins\$y\AP_STR_SmartImport.addin"
  [xml]$x=Get-Content $f -Raw
  if(!(Test-Path -LiteralPath $x.RevitAddIns.AddIn.Assembly)){throw 'Revit loader path failed'}
 }
}
if(Test-Path $manifest){throw 'Runner not clean'}
Msi '/i' 'fresh'
if(!(Test-Path $exe)){throw 'Manager missing'}
# No manual stage or activate before these assertions.
Check-CAD
Check-Revit
Write-Host 'PASS: clean MSI automatically registers both hosts and all 12 DLL targets.'
Manager @('--activate','AutoCAD','1.17.0')
Manager @('--rollback','AutoCAD')
Manager @('--rollback','Revit')
if(Test-Path $manifest){throw 'Fresh CAD rollback should restore absence'}
foreach($y in 2023..2027){if(Test-Path (Join-Path $env:APPDATA "Autodesk\Revit\Addins\$y\AP_STR_SmartImport.addin")){throw 'Fresh Revit rollback failed'}}
Msi '/x' 'uninstall'
# Fake a running AutoCAD process with a separate executable and lock legacy DLL.
New-Item (Split-Path $legacy) -ItemType Directory -Force|Out-Null
[IO.File]::WriteAllBytes($legacy,[byte[]](1,2,3,4));[IO.File]::WriteAllText($manifest,'legacy manifest')
$dh=(Get-FileHash $legacy).Hash;$mh=(Get-FileHash $manifest).Hash
$mock=Join-Path $env:RUNNER_TEMP 'acad.exe'
$mockSource=Join-Path $env:RUNNER_TEMP 'mockacad.cs'
[IO.File]::WriteAllText($mockSource,'class MockCad { static void Main(){ System.Threading.Thread.Sleep(300000); } }')
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /target:exe ("/out:"+$mock) $mockSource
if($LASTEXITCODE -ne 0){throw 'Mock build failed'}
$process=Start-Process $mock -PassThru
$locked=[IO.File]::Open($legacy,'Open','Read','Read')
try{
 Msi '/i' 'running-host'
 if($process.HasExited){throw 'Mock CAD closed by installer'}
 if((Get-FileHash $legacy).Hash -ne $dh -or (Get-FileHash $manifest).Hash -ne $mh){throw 'Running CAD files changed'}
 if(!(Test-Path (Join-Path $state 'AutoCAD.deferred.json'))){throw 'Missing deferred activation'}
 Check-Revit
 Manager @('--stage')
 if((Get-FileHash $legacy).Hash -ne $dh){throw 'Locked DLL changed'}
}finally{$locked.Dispose();if(!$process.HasExited){Stop-Process -Id $process.Id -Force};$process.WaitForExit()}
Manager @('--apply-pending')
Check-CAD
if(Test-Path (Join-Path $state 'AutoCAD.deferred.json')){throw 'Deferred flag not cleared'}
Manager @('--rollback','AutoCAD')
if((Get-FileHash $manifest).Hash -ne $mh){throw 'Legacy manifest rollback failed'}
Manager @('--rollback','Revit')
[IO.File]::AppendAllText((Join-Path $b 'Contents\LiveMsiVersions\1.17.0\2021\AP.Str.XClip.dll'),'tamper')
& $exe --activate AutoCAD 1.17.0
if($LASTEXITCODE -eq 0 -or (Get-FileHash $manifest).Hash -ne $mh){throw 'Tamper rejection failed'}
Write-Host 'PASS: automatic registration, open-host deferral (mock), locked DLL, rollback and integrity. Actual Autodesk runtime not tested.'
exit 0
