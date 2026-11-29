# Reuse the existing Full installer and its feature structure.
$ErrorActionPreference='Stop'
$root=(Get-Location).Path
$work=Join-Path $env:RUNNER_TEMP 'ap268-build'
$stage=Join-Path $work 'multihost-stage'
$publish=@()
foreach($y in 2023..2027){
 $dir=Join-Path $root "source\AP.BimTools\bin\publish\$y"
 if(!(Test-Path (Join-Path $stage "Revit\$y\AP.CadExport\CadSheetExport.Revit.dll"))){throw "Missing Revit $y candidate"}
 $old=Join-Path $dir 'AP.CadExport';if(Test-Path $old){Remove-Item $old -Recurse -Force}
 Copy-Item -Path (Join-Path $stage "Revit\$y\*") -Destination $dir -Recurse -Force
 $publish+=$dir
}
# The existing v268 script already injects the CAD feature into Installer.cs.
# Replace just that block with a multi-year equivalent; preserve AP feature setup.
$installer=Join-Path $root 'install\Installer.cs'
$utf8=New-Object System.Text.UTF8Encoding($true,$true)
$src=[IO.File]::ReadAllText($installer,$utf8)
$start=$src.IndexOf('var cseFeature = new Feature')
$end=$src.IndexOf('project.BuildMsi();',$start)
if($start -lt 0 -or $end -lt 0){throw 'Full installer injection anchor missing'}
$block=@'
var cseFeature = new Feature { Name = "CAD Export worker", Description = "AutoCAD 2021-2027 worker for AP-BIM CAD Export" };
var stage = System.IO.Path.Combine(System.Environment.GetEnvironmentVariable("RUNNER_TEMP"), "ap268-build", "multihost-stage");
var cseDirs = System.IO.Directory.GetDirectories(System.IO.Path.Combine(stage,"Desktop"))
    .Select(p => new Dir(System.IO.Path.GetFileName(p), new Files(cseFeature,System.IO.Path.Combine(p,"*.*")))).ToArray();
var headlessDirs = System.IO.Directory.GetDirectories(System.IO.Path.Combine(stage,"Headless"))
    .Select(p => new Dir(System.IO.Path.GetFileName(p), new Files(cseFeature,System.IO.Path.Combine(p,"*.*")))).ToArray();
project.Dirs = project.Dirs.Concat(new[] { new Dir(@"%CommonAppDataFolder%\Autodesk\ApplicationPlugins", cseDirs), new Dir(@"%ProgramFiles%\AP-BIM Tools\CAD Engine", headlessDirs) }).ToArray();
'@
$src=$src.Substring(0,$start)+$block+[Environment]::NewLine+$src.Substring($end)
[IO.File]::WriteAllText($installer,$src,$utf8)
$env:PATH=(Join-Path $work 'wix')+';'+$env:PATH
& dotnet run --project '.\install\Installer.csproj' -- '2.8.0' @publish
if($LASTEXITCODE -ne 0){throw 'Full 2.8.0 WixSharp build failed'}
$msi=Join-Path $root 'output\AP-BIM-Tools-2.8.0.msi'
if(!(Test-Path $msi)){throw 'Full 2.8.0 MSI not found'}
$rc=Join-Path $root 'output\AP-BIM-Tools-2.8.0-Full-DEV01.msi'
Move-Item -LiteralPath $msi -Destination $rc -Force
$extract=Join-Path $work 'full-280-dev01-admin-extract'
New-Item -ItemType Directory -Force $extract|Out-Null
$p=Start-Process msiexec.exe -ArgumentList @('/a',('"'+$rc+'"'),'/qn',('TARGETDIR="'+$extract+'"'),'/norestart') -Wait -PassThru
if($p.ExitCode -ne 0){throw "Full MSI administrative extraction failed: $($p.ExitCode)"}
$actual=@(Get-ChildItem -LiteralPath $extract -Recurse -File)
# Verify exact hashes and multiplicity of every CAD payload from staging in the Full MSI.
$expected=@(Get-ChildItem -LiteralPath $stage -Recurse -File|ForEach-Object {$_.Name+'|'+(Get-FileHash -LiteralPath $_.FullName).Hash})
$keys=@($actual|ForEach-Object {$_.Name+'|'+(Get-FileHash -LiteralPath $_.FullName).Hash})
$actualCount=@{};foreach($k in $keys){if(!$actualCount.ContainsKey($k)){$actualCount[$k]=0};$actualCount[$k]++}
foreach($k in $expected){if(!$actualCount.ContainsKey($k) -or $actualCount[$k] -lt 1){throw "Full MSI missing staged file: $k"};$actualCount[$k]--}
if(@($actual|Where-Object {$_.Name -eq 'AP.BimTools.dll'}).Count -ne 5){throw 'Full MSI must retain all 5 AP BIM Tools host modules'}
if(@($actual|Where-Object {$_.Name -eq 'AP.BimTools.Structure.dll'}).Count -ne 5){throw 'Full MSI missing Structure modules'}
if(@($actual|Where-Object {$_.Name -eq 'zzz.AP.BimTools.CadExport.addin'}).Count -ne 5){throw 'Full MSI must contain all 5 CAD manifests'}
if(@($actual|Where-Object {$_.Name -match '^(RevitAPI(UI)?|acmgd|accoremgd|acdbmgd|AcSmComponents)\.dll$'}).Count){throw 'Unexpected vendor reference packaged'}
$hash=(Get-FileHash -LiteralPath $rc).Hash.ToLowerInvariant()
"$hash  AP-BIM-Tools-2.8.0-Full-DEV01.msi"|Set-Content -LiteralPath (Join-Path $root 'output\Full-280-DEV01-SHA256.txt') -Encoding ASCII
Write-Host "Full multi-host candidate payload PASS: $rc"
