$ErrorActionPreference='Stop'
$msi=(Resolve-Path 'live-msi-output/AP_STR_V1.17.0_LIVE_UPDATE_x64.msi').Path
$log=Join-Path $PWD 'live-msi-output/install.log'
# A real MSI install while legacy DLL is locked. No actual Autodesk process.
$b=Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins\AP_STR_XClipCleaner.bundle'
$legacy=Join-Path $b 'Contents\2021\AP.Str.XClip.dll';$manifest=Join-Path $b 'PackageContents.xml'
if(Test-Path $legacy){throw 'Test runner not clean'}
New-Item (Split-Path $legacy) -ItemType Directory -Force|Out-Null
[IO.File]::WriteAllBytes($legacy,[byte[]](1,2,3,4));[IO.File]::WriteAllText($manifest,'legacy manifest')
$dh=(Get-FileHash $legacy).Hash;$mh=(Get-FileHash $manifest).Hash
$locked=[IO.File]::Open($legacy,'Open','Read','Read')
try{
 $p=Start-Process msiexec.exe -ArgumentList @('/i',('"'+$msi+'"'),'/qn','/norestart','/L*v',('"'+$log+'"')) -Wait -PassThru
 if($p.ExitCode -ne 0){throw "Live MSI installation failed: $($p.ExitCode)"}
 $exe=Join-Path $env:LOCALAPPDATA 'AP-STR\LiveMsiPackages\1.17.0\AP_UpdateCenter.exe'
 if(!(Test-Path $exe)){throw 'Installed update manager missing'}
 function Run-Manager([string[]]$a){& $exe @a;if($LASTEXITCODE -ne 0){throw "Manager failed: $a"}}
 Run-Manager @('--stage')
 Run-Manager @('--stage')
 if((Get-FileHash $legacy).Hash -ne $dh -or (Get-FileHash $manifest).Hash -ne $mh){throw 'Legacy file changed while locked'}
}finally{$locked.Dispose()}
Run-Manager @('--activate','AutoCAD','1.17.0')
[xml]$x=Get-Content $manifest -Raw
foreach($n in $x.SelectNodes('//ComponentEntry')){
 if($n.ModuleName -notlike './Contents/LiveMsiVersions/1.17.0/*' -or !(Test-Path (Join-Path $b $n.ModuleName))){throw 'CAD activation target failed'}
}
Run-Manager @('--rollback','AutoCAD')
if((Get-FileHash $manifest).Hash -ne $mh){throw 'CAD rollback failed'}
Run-Manager @('--activate','Revit','1.17.0')
foreach($y in 2023..2027){
 $f=Join-Path $env:APPDATA "Autodesk\Revit\Addins\$y\AP_STR_SmartImport.addin"
 [xml]$x=Get-Content $f -Raw
 if(!(Test-Path $x.RevitAddIns.AddIn.Assembly)){throw 'Revit activation target failed'}
}
Run-Manager @('--rollback','Revit')
foreach($y in 2023..2027){if(Test-Path (Join-Path $env:APPDATA "Autodesk\Revit\Addins\$y\AP_STR_SmartImport.addin")){throw 'Revit rollback failed'}}
[IO.File]::AppendAllText((Join-Path $b 'Contents\LiveMsiVersions\1.17.0\2021\AP.Str.XClip.dll'),'tamper')
& $exe --activate AutoCAD 1.17.0
if($LASTEXITCODE -eq 0 -or (Get-FileHash $manifest).Hash -ne $mh){throw 'Tamper rejection failed'}
Write-Host 'PASS: actual MSI, locked legacy DLL staging, both host manifest switches, rollback, checksum rejection. Autodesk runtime not tested.'
# The intentional negative test returned a nonzero native exit code.
# All assertions above must pass before resetting the workflow exit code.
exit 0

