$ErrorActionPreference='Stop'
$version='1.17.1'
$src=(Resolve-Path 'live-payload/payload').Path
$out=Join-Path $PWD 'live-msi-output'
$stage=Join-Path $out 'stage'
New-Item $stage -ItemType Directory -Force|Out-Null
Copy-Item -LiteralPath $src -Destination $stage -Recurse
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$exe=Join-Path $stage 'AP_UpdateCenter.exe'
& $csc /nologo /target:exe /platform:anycpu /optimize+ /r:System.Web.Extensions.dll /r:System.Xml.dll ("/out:"+$exe) (Join-Path $PSScriptRoot 'UpdateCenter.cs')
if($LASTEXITCODE -ne 0){throw 'Native updater compilation failed'}
Copy-Item (Join-Path $PSScriptRoot 'README.txt') $stage
# MSI owns only the isolated seed payload and manager, never the active DLLs
# or Autodesk manifests. Independent product identity from the classic MSI.
$script:ns='http://wixtoolset.org/schemas/v4/wxs'
$x=New-Object Xml.XmlDocument
function Node($parent,$name,$attrs){
 $n=$x.CreateElement($name,$script:ns);foreach($k in $attrs.Keys){$n.SetAttribute($k,[string]$attrs[$k])};[void]$parent.AppendChild($n);return $n
}
$r=Node $x 'Wix' @{}
$p=Node $r 'Package' @{Name='AP-STR Live Update 1.17.1';Manufacturer='AP-STR';Version=$version;UpgradeCode='90D8CFA1-A32A-42CC-83DD-9A09C1F8A170';Scope='perUser';InstallerVersion='500'}
$null=Node $p 'MajorUpgrade' @{DowngradeErrorMessage='A newer version of this Live Update package is installed.';Schedule='afterInstallInitialize'}
$null=Node $p 'MediaTemplate' @{EmbedCab='yes'}
$local=Node $p 'StandardDirectory' @{Id='LocalAppDataFolder'}
$a=Node $local 'Directory' @{Id='APROOT';Name='AP-STR'}
$b=Node $a 'Directory' @{Id='LIVEBASE';Name='LiveMsiPackages'}
$install=Node $b 'Directory' @{Id='INSTALLDIR';Name=$version}
$feature=Node $p 'Feature' @{Id='Main';Title='AP-STR Live Update';Level='1'}
$menu=Node $p 'StandardDirectory' @{Id='ProgramMenuFolder'}
$shortcut=Node $menu 'Component' @{Id='MenuLink';Guid='B0CFD792-FC0B-46E2-B774-5E37D4170B17'}
$null=Node $shortcut 'Shortcut' @{Id='LaunchManager';Name='AP-STR Live Update 1.17.1';Target='[INSTALLDIR]AP_UpdateCenter.exe';WorkingDirectory='INSTALLDIR'}
$null=Node $shortcut 'RegistryValue' @{Root='HKCU';Key='Software\AP-STR\LiveMsi\1.17.1';Name='MenuLink';Type='integer';Value='1';KeyPath='yes'}
$null=Node $feature 'ComponentRef' @{Id='MenuLink'}
$dirs=@{};$prefix=$stage.TrimEnd('\')+'\';$i=0;$managerFile=$null
foreach($file in (Get-ChildItem $stage -File -Recurse|Sort-Object FullName)){
 $relative=$file.FullName.Substring($prefix.Length);$parts=$relative.Split('\');$parent=$install;$sub=''
 for($j=0;$j -lt $parts.Length-1;$j++){
  $sub=if($sub){$sub+'\'+$parts[$j]}else{$parts[$j]}
  if(!$dirs.ContainsKey($sub)){$dirs[$sub]=Node $parent 'Directory' @{Id=('D'+$dirs.Count);Name=$parts[$j]}}
  $parent=$dirs[$sub]
 }
 $i++;$id='C'+$i
 $c=Node $parent 'Component' @{Id=$id;Guid=[guid]::NewGuid().ToString()}
 $null=Node $c 'File' @{Id=('F'+$i);Source=$file.FullName;Name=$file.Name}
 if($relative -eq 'AP_UpdateCenter.exe'){$managerFile='F'+$i}
 $null=Node $c 'RegistryValue' @{Root='HKCU';Key='Software\AP-STR\LiveMsi\1.17.1';Name=$id;Type='integer';Value='1';KeyPath='yes'}
 $null=Node $feature 'ComponentRef' @{Id=$id}
}
if(!$managerFile){throw 'Missing update manager file ID'}
# Per-user deferred action runs after payload installation, without PowerShell.
# Independent durable state and journal survive MSI repair/uninstall.
$null=Node $p 'CustomAction' @{Id='AutoRegisterAPSTR';FileRef=$managerFile;ExeCommand='--install';Execute='deferred';Impersonate='yes';Return='check'}
$seq=Node $p 'InstallExecuteSequence' @{}
$null=Node $seq 'Custom' @{Action='AutoRegisterAPSTR';After='InstallFiles';Condition='NOT Installed'}
$wxs=Join-Path $out 'LiveUpdate.wxs';$x.Save($wxs)
$msi=Join-Path $out 'AP_STR_V1.17.1_LIVE_UPDATE_x64.msi'
wix build -arch x64 $wxs -o $msi
if($LASTEXITCODE -ne 0){throw 'Live MSI build failed'}
