using Installer;
using WixSharp;
using WixSharp.CommonTasks;
using WixSharp.Controls;

if (args.Length < 2) throw new ArgumentException("Usage: Installer <version> <publishDir1> [publishDir2 ...]");
const string outputName = "AP-BIM-Tools";
const string projectName = "AP-BIM Tools";
var versioning = Versioning.CreateFromVersionString(args[0]);
var project = new Project
{
    OutDir = "output",
    Name = projectName,
    Platform = Platform.x64,
    UI = WUI.WixUI_FeatureTree,
    MajorUpgrade = MajorUpgrade.Default,
    GUID = new Guid("39A83E67-0A17-48A0-B328-68386F8CE19B"),
    BannerImage = @"install\Resources\Icons\BannerImage.png",
    BackgroundImage = @"install\Resources\Icons\BackgroundImage.png",
    Version = versioning.VersionPrefix,
    ControlPanelInfo = { Manufacturer = "AP", ProductIcon = @"install\Resources\Icons\ShellIcon.ico" }
};
var wixEntities = Generator.GenerateWixEntities(args[1..]);
project.RemoveDialogsBetween(NativeDialogs.WelcomeDlg, NativeDialogs.CustomizeDlg);
project.Scope = InstallScope.perMachine;
project.OutFileName = $"{outputName}-{versioning.Version}";
project.Dirs = wixEntities.GroupBy(entity => entity.Version switch { >= 2027 => @"%ProgramFiles%\Autodesk\Revit\Addins", _ => @"%CommonAppDataFolder%\Autodesk\Revit\Addins" })
    .Select(root => new Dir(root.Key, [.. root.Select(entity => entity.Directory)])).ToArray();

var stage = Environment.GetEnvironmentVariable("AP_STAGE_DIR");
if (string.IsNullOrWhiteSpace(stage))
{
    var tempRoot = Environment.GetEnvironmentVariable("RUNNER_TEMP") ?? Path.GetTempPath();
    stage = Path.Combine(tempRoot, "ap-cad-build", "multihost-stage");
}
if (!Directory.Exists(stage)) throw new DirectoryNotFoundException($"CAD staging directory not found: {stage}");

var cseFeature = new Feature { Name = "CAD Export worker", Description = "AutoCAD 2021-2027 worker for AP-BIM CAD Export" };
var cseDirs = Directory.GetDirectories(Path.Combine(stage, "Desktop"))
    .Select(p => new Dir(Path.GetFileName(p), new Files(cseFeature, Path.Combine(p, "*.*")))).ToArray();
var headlessDirs = Directory.GetDirectories(Path.Combine(stage, "Headless"))
    .Select(p => new Dir(Path.GetFileName(p), new Files(cseFeature, Path.Combine(p, "*.*")))).ToArray();
project.Dirs = project.Dirs.Concat(new[]
{
    new Dir(@"%CommonAppDataFolder%\Autodesk\ApplicationPlugins", cseDirs),
    new Dir(@"%ProgramFiles%\AP-BIM Tools\CAD Engine", headlessDirs)
}).ToArray();

project.WixSourceGenerated += doc =>
{
    var pkg = doc.Descendants().Single(x => x.Name.LocalName == "Package");
    var ns = pkg.Name.Namespace;
    // Normalize all Revit year directories (2023-2027) under the CommonAppData INSTALLDIR parent.
    var revitRoot = pkg.Descendants().Single(x => x.Name.LocalName == "Directory" && (string?)x.Attribute("Id") == "INSTALLDIR");
    if (!revitRoot.Ancestors().Any(x => (string?)x.Attribute("Id") == "CommonAppDataFolder"))
        throw new Exception("Full INSTALLDIR is not under CommonAppDataFolder");
    foreach (int y in Enumerable.Range(2023, 5))
    {
        var year = pkg.Descendants().Single(x => x.Name.LocalName == "Directory" && (string?)x.Attribute("Id") == "INSTALL" + y);
        if (year.Parent != revitRoot)
        {
            year.Remove();
            revitRoot.Add(year);
        }
        if ((string?)year.Attribute("Name") != y.ToString())
            throw new Exception("Invalid Full Revit year directory: " + y);
    }
    var upgrade = pkg.Elements().Single(x => x.Name.LocalName == "MajorUpgrade");
    upgrade.SetAttributeValue("AllowSameVersionUpgrades", "yes");
    upgrade.SetAttributeValue("IgnoreLanguage", "yes");
    upgrade.SetAttributeValue("MigrateFeatures", "no");
    upgrade.SetAttributeValue("Schedule", "afterInstallInitialize");

    var roam = pkg.Descendants().SingleOrDefault(x => (x.Name.LocalName == "StandardDirectory" || x.Name.LocalName == "Directory") && (string?)x.Attribute("Id") == "AppDataFolder");
    if (roam == null)
    {
        roam = new System.Xml.Linq.XElement(ns + "StandardDirectory", new System.Xml.Linq.XAttribute("Id", "AppDataFolder"));
        pkg.Add(roam);
    }
    System.Xml.Linq.XElement EnsureDir(System.Xml.Linq.XElement parent, string id, string name)
    {
        var d = new System.Xml.Linq.XElement(ns + "Directory", new System.Xml.Linq.XAttribute("Id", id), new System.Xml.Linq.XAttribute("Name", name));
        parent.Add(d);
        return d;
    }
    var addins = EnsureDir(EnsureDir(EnsureDir(roam, "ApLegacyAutodesk", "Autodesk"), "ApLegacyRevit", "Revit"), "ApLegacyAddins", "Addins");
    var manifestFiles = pkg.Descendants().Where(x => x.Name.LocalName == "File" &&
        (string.Equals((string?)x.Attribute("Name"), "zzz.AP.BimTools.CadExport.addin", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(Path.GetFileName((string?)x.Attribute("Source") ?? ""), "zzz.AP.BimTools.CadExport.addin", StringComparison.OrdinalIgnoreCase))).ToArray();
    if (manifestFiles.Length != 5) throw new Exception("Full CAD manifest count mismatch: " + manifestFiles.Length);
    var seen = new HashSet<int>();
    foreach (var file in manifestFiles)
    {
        var source = (string?)file.Attribute("Source") ?? "";
        int year;
        if (!int.TryParse(Path.GetFileName(Path.GetDirectoryName(source)), out year) || year < 2023 || year > 2027)
        {
            var yearDir = file.Ancestors().FirstOrDefault(x => x.Name.LocalName == "Directory" &&
                new[] { "2023", "2024", "2025", "2026", "2027" }.Contains((string?)x.Attribute("Name")));
            if (yearDir == null || !int.TryParse((string?)yearDir.Attribute("Name"), out year))
                throw new Exception("Cannot identify Full CAD manifest year: " + source);
        }
        if (!seen.Add(year)) throw new Exception("Duplicate Full CAD manifest year " + year);
        var comp = file.Ancestors().First(x => x.Name.LocalName == "Component");
        var d = EnsureDir(addins, "ApLegacyYear" + year, year.ToString());
        foreach (var entry in new[] { new[] { "ApLegacyUserFull", "AP.BimTools.addin" }, new[] { "ApLegacyUserCad", "zzz.AP.BimTools.CadExport.addin" } })
            comp.Add(new System.Xml.Linq.XElement(ns + "RemoveFile",
                new System.Xml.Linq.XAttribute("Id", entry[0] + year),
                new System.Xml.Linq.XAttribute("Name", entry[1]),
                new System.Xml.Linq.XAttribute("Directory", (string)d.Attribute("Id")!),
                new System.Xml.Linq.XAttribute("On", "install")));
    }
};

project.BuildMsi();
