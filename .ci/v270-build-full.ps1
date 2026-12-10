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

project.WixSourceGenerated += doc =>
{
    var pkg = doc.Descendants().Single(x => x.Name.LocalName == "Package");
    var ns = pkg.Name.Namespace;
    // WixSharp placed INSTALL2027 under ProgramFiles64Folder in the
    // previous actual installation. Normalize all year directories to
    // the same verified CommonAppData INSTALLDIR parent before MSI build.
    var revitRoot = pkg.Descendants().Single(x => x.Name.LocalName=="Directory" && (string)x.Attribute("Id")=="INSTALLDIR");
    if(!revitRoot.Ancestors().Any(x => (string)x.Attribute("Id")=="CommonAppDataFolder"))
        throw new System.Exception("Full INSTALLDIR is not under CommonAppDataFolder");
    foreach(int y in System.Linq.Enumerable.Range(2023,5))
    {
        var year = pkg.Descendants().Single(x => x.Name.LocalName=="Directory" && (string)x.Attribute("Id")=="INSTALL"+y);
        if(year.Parent!=revitRoot)
        {
            year.Remove();
            revitRoot.Add(year);
        }
        if((string)year.Attribute("Name")!=y.ToString())
            throw new System.Exception("Invalid Full Revit year directory: "+y);
    }
    var upgrade = pkg.Elements().Single(x => x.Name.LocalName == "MajorUpgrade");
    upgrade.SetAttributeValue("AllowSameVersionUpgrades", "yes");
    upgrade.SetAttributeValue("IgnoreLanguage", "yes");
    upgrade.SetAttributeValue("MigrateFeatures", "no");
    upgrade.SetAttributeValue("Schedule", "afterInstallInitialize");
    var roam = pkg.Descendants().SingleOrDefault(x => (x.Name.LocalName == "StandardDirectory" || x.Name.LocalName == "Directory") && (string)x.Attribute("Id") == "AppDataFolder");
    if (roam == null)
    {
        roam = new System.Xml.Linq.XElement(ns+"StandardDirectory", new System.Xml.Linq.XAttribute("Id","AppDataFolder"));
        pkg.Add(roam);
    }
    System.Func<System.Xml.Linq.XElement,string,string,System.Xml.Linq.XElement> dir = (parent,id,name) =>
    {
        var d = new System.Xml.Linq.XElement(ns+"Directory",new System.Xml.Linq.XAttribute("Id",id),new System.Xml.Linq.XAttribute("Name",name));
        parent.Add(d); return d;
    };
    var addins = dir(dir(dir(roam,"ApLegacyAutodesk","Autodesk"),"ApLegacyRevit","Revit"),"ApLegacyAddins","Addins");
    var manifestFiles = pkg.Descendants().Where(x => x.Name.LocalName == "File" &&
       (string.Equals((string)x.Attribute("Name"),"zzz.AP.BimTools.CadExport.addin",System.StringComparison.OrdinalIgnoreCase) ||
        string.Equals(System.IO.Path.GetFileName((string)x.Attribute("Source") ?? ""),"zzz.AP.BimTools.CadExport.addin",System.StringComparison.OrdinalIgnoreCase))).ToArray();
    if (manifestFiles.Length != 5) throw new System.Exception("Full CAD manifest count mismatch: "+manifestFiles.Length);
    var seen = new System.Collections.Generic.HashSet<int>();
    foreach(var file in manifestFiles)
    {
        var source = (string)file.Attribute("Source") ?? "";
        int year;
        if(!int.TryParse(System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(source)),out year) || year<2023 || year>2027)
        {
            var yearDir = file.Ancestors().FirstOrDefault(x => x.Name.LocalName=="Directory" &&
                new[]{"2023","2024","2025","2026","2027"}.Contains((string)x.Attribute("Name")));
            if(yearDir==null || !int.TryParse((string)yearDir.Attribute("Name"),out year))
                throw new System.Exception("Cannot identify Full CAD manifest year: "+source);
        }
        if(!seen.Add(year)) throw new System.Exception("Duplicate Full CAD manifest year "+year);
        var comp = file.Ancestors().First(x=>x.Name.LocalName=="Component");
        var d = dir(addins,"ApLegacyYear"+year,year.ToString());
        foreach(var entry in new[]{new[]{"ApLegacyUserFull","AP.BimTools.addin"},new[]{"ApLegacyUserCad","zzz.AP.BimTools.CadExport.addin"}})
            comp.Add(new System.Xml.Linq.XElement(ns+"RemoveFile",new System.Xml.Linq.XAttribute("Id",entry[0]+year),
                new System.Xml.Linq.XAttribute("Name",entry[1]),new System.Xml.Linq.XAttribute("Directory",(string)d.Attribute("Id")),new System.Xml.Linq.XAttribute("On","install")));
    }
};

'@
$src=$src.Substring(0,$start)+$block+[Environment]::NewLine+$src.Substring($end)
[IO.File]::WriteAllText($installer,$src,$utf8)
$env:PATH=(Join-Path $work 'wix')+';'+$env:PATH
& dotnet run --project '.\install\Installer.csproj' -- '2.7.14' @publish
if($LASTEXITCODE -ne 0){throw 'Full 2.7.14 WixSharp build failed'}
$msi=Join-Path $root 'output\AP-BIM-Tools-2.7.14.msi'
if(!(Test-Path $msi)){throw 'Full 2.7.14 MSI not found'}
$rc=Join-Path $root 'output\AP-BIM-Tools-2.7.14-Full-RC.msi'
Move-Item -LiteralPath $msi -Destination $rc -Force
$extract=Join-Path $work 'full-2714-admin-extract'
New-Item -ItemType Directory -Force $extract|Out-Null
$p=Start-Process msiexec.exe -ArgumentList @('/a',('"'+$rc+'"'),'/qn',('TARGETDIR="'+$extract+'"'),'/norestart') -Wait -PassThru
if($p.ExitCode -ne 0){throw "Full MSI administrative extraction failed: $($p.ExitCode)"}
$actual=@(Get-ChildItem -LiteralPath $extract -Recurse -File)
# Verify exact hashes and multiplicity of every CAD payload from staging in the Full MSI.
$expected=@(Get-ChildItem -LiteralPath $stage -Recurse -File|ForEach-Object {$_.Name+'|'+(Get-FileHash -LiteralPath $_.FullName).Hash})
$keys=@($actual|ForEach-Object {$_.Name+'|'+(Get-FileHash -LiteralPath $_.FullName).Hash})
$actualCount=@{};foreach($k in $keys){if(!$actualCount.ContainsKey($k)){$actualCount[$k]=0};$actualCount[$k]++}
foreach($k in $expected){if(!$actualCount.ContainsKey($k) -or $actualCount[$k] -lt 1){throw "Full MSI missing staged file: $k"};$actualCount[$k]--}
# Verify both actual manifests live under ProgramData, not just file counts.
foreach($y in 2023..2027){
 foreach($n in @('AP.BimTools.addin','zzz.AP.BimTools.CadExport.addin')){
  $found=@($actual|Where-Object {$_.Name -eq $n -and $_.FullName -match ('[\\/]Autodesk[\\/]Revit[\\/]Addins[\\/]'+$y+'[\\/]'+[regex]::Escape($n)+'$') -and $_.FullName -notmatch '[\\/](PFiles64|ProgramFiles64Folder|Program Files)[\\/]'})
  if($found.Count -ne 1){throw "Full MSI wrong host manifest location: $y/$n"}
 }
}
if(@($actual|Where-Object {$_.Name -eq 'AP.BimTools.dll'}).Count -ne 5){throw 'Full MSI must retain all 5 AP BIM Tools host modules'}
if(@($actual|Where-Object {$_.Name -eq 'zzz.AP.BimTools.CadExport.addin'}).Count -ne 5){throw 'Full MSI must contain all 5 CAD manifests'}
if(@($actual|Where-Object {$_.Name -match '^(RevitAPI(UI)?|acmgd|accoremgd|acdbmgd|AcSmComponents)\.dll$'}).Count){throw 'Unexpected vendor reference packaged'}
$hash=(Get-FileHash -LiteralPath $rc).Hash.ToLowerInvariant()
"$hash  AP-BIM-Tools-2.7.14-Full-RC.msi"|Set-Content -LiteralPath (Join-Path $root 'output\Full-2714-SHA256.txt') -Encoding ASCII
Write-Host "Full multi-host candidate payload PASS: $rc"
