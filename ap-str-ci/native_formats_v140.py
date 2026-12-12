from pathlib import Path
import sys
root=Path(sys.argv[1])
def edit(file, pairs):
    p=root/file
    s=p.read_text(encoding="utf-8-sig")
    for old,new in pairs:
        assert s.count(old)==1,(file,old[:160],s.count(old))
        s=s.replace(old,new,1)
    p.write_text(s,encoding="utf-8")
def write(file,s):
    (root/file).write_text(s,encoding="utf-8")

write("revit/CadFormatPolicy.cs",r'''using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AP.Str.SmartImport {
internal sealed class CadFormat {
    internal readonly string Name,Options;
    internal readonly bool Drawing;
    internal readonly string[] Extensions;
    internal CadFormat(string name,string options,bool drawing,params string[] extensions){Name=name;Options=options;Drawing=drawing;Extensions=extensions;}
    internal string Filter=>Name+" ("+string.Join("; ",Extensions.Select(x=>"*"+x))+")";
}
internal static class CadFormatPolicy {
    internal const string Supported="All supported CAD formats";
    internal const string All="All files (*.*)";
    internal static readonly CadFormat[] Formats={
        new CadFormat("DWG Files","DWGImportOptions",true,".dwg"),
        new CadFormat("DXF Files","DWGImportOptions",true,".dxf"),
        new CadFormat("FormIt Files","AXMImportOptions",false,".axm"),
        new CadFormat("ACIS SAT Files","SATImportOptions",false,".sat"),
        new CadFormat("DGN Files","DGNImportOptions",true,".dgn"),
        new CadFormat("OBJ Files","OBJImportOptions",false,".obj"),
        new CadFormat("Rhino Files","ImportOptions3DM",false,".3dm"),
        new CadFormat("SketchUp Files","SKPImportOptions",false,".skp"),
        new CadFormat("STL Files","STLImportOptions",false,".stl"),
        new CadFormat("STEP Files","STEPImportOptions",false,".step",".stp",".stpz")
    };
    internal static CadFormat Find(string path){
        string ext=Path.GetExtension(path);
        return Formats.FirstOrDefault(f=>f.Extensions.Contains(ext,StringComparer.OrdinalIgnoreCase));
    }
    internal static bool Matches(string path,string filter,IEnumerable<CadFormat> supported){
        if(filter==All)return true;
        var format=Find(path);
        return format!=null&&supported.Contains(format)&&(filter==Supported||filter==format.Filter);
    }
    internal static string DriveName(string root,string label,string fallback){
        string letter=(root??"").TrimEnd('\\','/');
        return (string.IsNullOrWhiteSpace(label)?fallback:label.Trim())+" ("+letter+")";
    }
}
}
''')
write("revit/NativeCadImport.cs",r'''using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace AP.Str.SmartImport {
public partial class ImportCommand {
    static Type FormatOptions(CadFormat f)=>f==null?null:typeof(Document).Assembly.GetType("Autodesk.Revit.DB."+f.Options,false);
    static MethodInfo FormatMethod(CadFormat f){
        var type=FormatOptions(f);
        if(type==null||!typeof(BaseImportOptions).IsAssignableFrom(type)||type.GetConstructor(Type.EmptyTypes)==null)return null;
        var parameters=f.Drawing?new[]{typeof(string),type,typeof(View),typeof(ElementId).MakeByRefType()}:new[]{typeof(string),type,typeof(View)};
        var method=typeof(Document).GetMethod("Import",parameters);
        if(method==null||method.ReturnType!=(f.Drawing?typeof(bool):typeof(ElementId)))return null;
        return method;
    }
    static bool SupportsFormat(CadFormat f)=>FormatMethod(f)!=null;
    static bool PackView(View v)=>v is ViewDrafting||(v is ViewPlan vp&&vp.GenLevel!=null&&(v.ViewType==ViewType.FloorPlan||v.ViewType==ViewType.EngineeringPlan));
    static bool NativeView(View v,CadFormat f,bool thisViewOnly){
        if(v==null||v.IsTemplate||f==null)return false;
        if(thisViewOnly)return f.Drawing&&PackView(v);
        // Model imports are intentionally restricted to a plan with a level or
        // a non-perspective 3D view; no silent model import in a drafting view.
        return (v is ViewPlan p&&p.GenLevel!=null)||(v is View3D t&&!t.IsPerspective);
    }
    static Result ImportNative(UIDocument ui,Document doc,string path,ImportSettings s,ImportPreferences prefs){
        var f=CadFormatPolicy.Find(path);var method=FormatMethod(f);
        if(method==null)throw new NotSupportedException("This Revit API does not expose an importer for "+Path.GetExtension(path));
        if(!File.Exists(path))throw new FileNotFoundException("Source file not found.",path);
        if(FileBrowserPolicy.IsDwg(path)&&File.Exists(path+".apxrevit.xml"))throw new InvalidOperationException("A Revit Pack appeared after selection. Reopen Smart CAD Import to preserve its images.");
        if(!NativeView(s.Target,f,s.ThisViewOnly))throw new InvalidOperationException("Select a compatible target view.");
        var failures=new ImportFailures();
        ElementId id;
        using(var options=(BaseImportOptions)Activator.CreateInstance(FormatOptions(f))){
            options.ThisViewOnly=s.ThisViewOnly;options.Placement=s.Placement;
            if(s.UnitName=="Auto-Detect")options.Unit=ImportUnit.Default;
            else{double scale;options.Unit=Units(s.UnitName,out scale);}
            if(f.Drawing){options.ColorMode=s.Color;options.VisibleLayersOnly=s.VisibleOnly;}
            if(options is DWGImportOptions dwgOptions)dwgOptions.AutoCorrectAlmostVHLines=s.Correct;
            using(var tx=new Transaction(doc,"AP-GEN Native CAD Import")){
                if(tx.Start()!=TransactionStatus.Started)throw new InvalidOperationException("Cannot start native import.");
                tx.SetFailureHandlingOptions(tx.GetFailureHandlingOptions().SetFailuresPreprocessor(failures).SetClearAfterRollback(true));
                try{
                    object[] args=f.Drawing?new object[]{path,options,s.Target,null}:new object[]{path,options,s.Target};
                    object result;
                    try{result=method.Invoke(doc,args);}catch(TargetInvocationException ex){throw ex.InnerException??ex;}
                    if(f.Drawing){
                        if(!(result is bool success)||!success)throw new InvalidOperationException("Revit native import returned false.");
                        id=args[3] as ElementId;
                    }else id=result as ElementId;
                    doc.Regenerate();
                    if(id==null||id==ElementId.InvalidElementId||doc.GetElement(id)==null)throw new InvalidOperationException("Revit did not create an imported element.");
                    if(tx.Commit()!=TransactionStatus.Committed)throw new InvalidOperationException("Native import transaction did not commit.");
                }catch{if(tx.GetStatus()==TransactionStatus.Started)tx.RollBack();throw;}
            }
        }
        string warning;if(!prefs.TrySave(out warning))failures.Warnings.Add(warning);
        try{if(ui.ActiveView.Id!=s.Target.Id)ui.ActiveView=s.Target;}catch(System.Exception ex){failures.Warnings.Add("Imported; could not activate target view: "+ex.Message);}
        TaskDialog.Show("AP-GEN - Smart Import",f.Name+" imported using Revit native API.\nView: "+s.Target.Name+"\nAP-STR image embedding: not applicable (no Revit Pack)."+(failures.Warnings.Count>0?"\nWarnings: "+string.Join("; ",failures.Warnings.Distinct()):""));
        return Result.Succeeded;
    }
}
}
''')
edit("revit/SmartImport.cs",[
('view=settings.Target;double scale;', 'if(p==null)return ImportNative(ui,doc,dwg,settings,preferences);\n            view=settings.Target;double scale;'),
('Import CAD geometry and images into a 2D view. Set colors, layers, units, placement and target plan/level.', 'Import CAD formats using Revit native API; DWG Revit Pack preserves embedded images.')
])
edit("revit/ImportPreferences.cs",[
('internal bool Correct=true,RememberTarget=false;', 'internal bool Correct=true,RememberTarget=false,NativeViewOnly=true;\n    internal string FileFilter="All supported CAD formats";'),
('Folder=Get("folder"),FileName=Get("fileName"),','Folder=Get("folder"),FileName=Get("fileName"),FileFilter=Get("fileFilter","All supported CAD formats"),NativeViewOnly=Flag("nativeViewOnly",true),'),
('new XElement("fileName",FileName),','new XElement("fileName",FileName),new XElement("fileFilter",FileFilter),new XElement("nativeViewOnly",NativeViewOnly),')
])
edit("revit/ImportSettings.cs",[
('internal bool VisibleOnly,Correct;', 'internal bool VisibleOnly,Correct,ThisViewOnly=true;'),
('return plan==null?"Drafting | "+View.Name:', 'return plan==null?(View is View3D?"3D | ":"Drafting | ")+View.Name:'),
('internal string FullPath;internal bool Folder,Drive;', 'internal string FullPath,DriveTitle;internal bool Folder,Drive;'),
('public override string ToString()=>FileBrowserPolicy.DisplayName(FullPath);','public override string ToString()=>Drive&&!string.IsNullOrWhiteSpace(DriveTitle)?DriveTitle:FileBrowserPolicy.DisplayName(FullPath);'),
('new WF.Label{Text="Select a DWG with a Revit Pack."', 'new WF.Label{Text="Select a CAD file or Revit Pack."'),
('new WF.Label{Text="No DWG selected"', 'new WF.Label{Text="No file selected"'),
('Pack pack;', 'Pack pack;\n        CadFormat nativeFormat;\n        bool acceptedNative;\n        readonly WF.CheckBox nativeViewOnly=new WF.CheckBox{Text="Current view only (native 2D)",AutoSize=true,Checked=true};'),
('prefs=ImportPreferences.Read();selectedLayers=', 'prefs=ImportPreferences.Read();nativeViewOnly.Checked=prefs.NativeViewOnly;selectedLayers='),
('Text="IMPORT CAD + IMAGES"', 'Text="IMPORT CAD + IMAGES / 3D FORMATS"'),
('v is ViewDrafting||(v is ViewPlan vp&&vp.GenLevel!=null&&(v.ViewType==ViewType.FloorPlan||v.ViewType==ViewType.EngineeringPlan))','PackView(v)||(v is View3D v3&&!v3.IsPerspective)'),
('grid.Controls.Add(rememberTarget,0,6);grid.SetColumnSpan(rememberTarget,2);','var checks=new WF.FlowLayoutPanel{AutoSize=true,Dock=WF.DockStyle.Fill,WrapContents=true};checks.Controls.Add(rememberTarget);checks.Controls.Add(nativeViewOnly);grid.Controls.Add(checks,0,6);grid.SetColumnSpan(checks,2);'),
('Current view only: ON. Images are embedded with original colors.\\r\\nAuto-Detect reads INSUNITS (unitless defaults to mm).','Revit Pack: current view only; images embedded. Native 3D: model import.\\r\\nAuto-Detect uses Revit native units for ordinary files.'),
('target.SelectedIndexChanged+=(s,e)=>UpdateImport();','target.SelectedIndexChanged+=(s,e)=>UpdateImport();nativeViewOnly.CheckedChanged+=(s,e)=>UpdateImport();'),
('void UpdateImport(){ok.Enabled=!accepting&&pack!=null&&target.SelectedIndex>=0;}','''void UpdateImport(){
            var choice=target.SelectedItem as TargetChoice;
            bool packMode=pack!=null,normal=nativeFormat!=null;
            nativeViewOnly.Visible=nativeViewOnly.Enabled=normal&&nativeFormat.Drawing;
            colors.Enabled=layers.Enabled=packMode||(normal&&nativeFormat.Drawing);
            correct.Enabled=packMode||(normal&&nativeFormat.Options=="DWGImportOptions");
            units.Enabled=position.Enabled=packMode||normal;
            layerList.Enabled=packMode&&layers.SelectedIndex==2;
            ok.Enabled=!accepting&&choice!=null&&Dwg!=null&&(packMode?PackView(choice.View):normal&&NativeView(choice.View,nativeFormat,nativeFormat.Drawing&&nativeViewOnly.Checked));
        }'''),
('Description="Choose a folder with exported DWG files"','Description="Choose a folder containing CAD files"'),
('if(FileBrowserPolicy.IsDwg(path)){string full=Path.GetFullPath(path);Navigate(Path.GetDirectoryName(full),full);}', 'if(File.Exists(path)){string full=Path.GetFullPath(path);SelectFilterForFile(full);Navigate(Path.GetDirectoryName(full),full);}'),
('pack=null;Dwg=null;previewHash=null;summary.Text="Select a DWG with a Revit Pack.";selectedFile.Text="No DWG selected";','pack=null;nativeFormat=null;acceptedNative=false;Dwg=null;previewHash=null;summary.Text="Select a CAD file or Revit Pack.";selectedFile.Text="No file selected";'),
('Double-click a folder to open it, or select a DWG.','Double-click a folder to open it, or select a CAD file.'),
('Dwg=item.FullPath;selectedFile.Text=Path.GetFileName(Dwg);\n            try {','''Dwg=item.FullPath;selectedFile.Text=Path.GetFileName(Dwg);
            if(!FileBrowserPolicy.IsDwg(Dwg)||!File.Exists(Dwg+".apxrevit.xml")){
                var f=CadFormatPolicy.Find(Dwg);
                if(f!=null&&SupportsFormat(f)){
                    nativeFormat=f;summary.Text=Path.GetFileName(Dwg)+"\\r\\n"+f.Name+" | Revit native import";
                    SetStatus(f.Drawing?"Native CAD: no AP-STR image pack. Select compatible view.":"Native 3D geometry: select a level plan or 3D view. Current view only is unavailable.");
                }else{
                    summary.Text=Path.GetFileName(Dwg)+"\\r\\nNot supported by the running Revit API.";
                    SetStatus("This file can be browsed but cannot be imported here.",true);
                }
                UpdateLayers();UpdateImport();return;
            }
            try {'''),
('var choice=target.SelectedItem as TargetChoice;if(choice==null||pack==null||Dwg==null||accepting)return;','var choice=target.SelectedItem as TargetChoice;if(choice==null||(pack==null&&nativeFormat==null)||Dwg==null||accepting||!ok.Enabled)return;'),
('string manifest=Dwg+".apxrevit.xml";\n                if(!string.Equals(previewHash,Hash(manifest),StringComparison.OrdinalIgnoreCase))throw new IOException("Package changed. Refresh and select the DWG again.");\n                var p=ImportCommand.Load(Dwg);\n                if(!string.Equals(previewHash,Hash(manifest),StringComparison.OrdinalIgnoreCase))throw new IOException("Package changed during verification. Refresh and select again.");',
'''Pack p=null;
                if(pack!=null){
                    string manifest=Dwg+".apxrevit.xml";
                    if(!string.Equals(previewHash,Hash(manifest),StringComparison.OrdinalIgnoreCase))throw new IOException("Package changed. Refresh and select the DWG again.");
                    p=ImportCommand.Load(Dwg);
                    if(!string.Equals(previewHash,Hash(manifest),StringComparison.OrdinalIgnoreCase))throw new IOException("Package changed during verification. Refresh and select again.");
                }else if(nativeFormat==null||!File.Exists(Dwg)||!SupportsFormat(nativeFormat))throw new IOException("File no longer available or unsupported.");'''),
('Settings=new ImportSettings{Target=choice.View,','Settings=new ImportSettings{ThisViewOnly=p!=null||(nativeFormat!=null&&nativeFormat.Drawing&&nativeViewOnly.Checked),Target=choice.View,'),
('Preferences=new ImportPreferences{Folder=folder,','Preferences=new ImportPreferences{FileFilter=(string)fileFilter.SelectedItem,NativeViewOnly=nativeViewOnly.Checked,Folder=folder,'),
('LayerMode=(string)layers.SelectedItem,','LayerMode=p==null&&nativeFormat!=null&&!nativeFormat.Drawing?preferredLayerMode:(string)layers.SelectedItem,'),
('ValidatedPack=p;', 'ValidatedPack=p;acceptedNative=p==null&&nativeFormat!=null;'),
('if(ValidatedPack!=null){DialogResult=', 'if(ValidatedPack!=null||acceptedNative){DialogResult=')
])
edit("revit/NativeBrowser.cs",[
('readonly WF.CheckBox showAssets=', 'readonly WF.ComboBox fileFilter=new WF.ComboBox{Dock=WF.DockStyle.Fill,DropDownStyle=WF.ComboBoxStyle.DropDownList};\n        readonly CadFormat[] supportedFormats=CadFormatPolicy.Formats.Where(SupportsFormat).ToArray();\n        readonly WF.CheckBox showAssets='),
('AddIcon("dwg","drawing.dwg",false);','AddIcon("dwg","drawing.dwg",false);\n            AddIcon("file","file.unknown",false);\n            foreach(var f in CadFormatPolicy.Formats)foreach(var ext in f.Extensions)if(ext!=".dwg")AddIcon("ext"+ext,"drawing"+ext,false);'),
('showAssets.CheckedChanged+=(s,e)=>RefreshLocation();','''fileFilter.Items.Add(CadFormatPolicy.Supported);
            foreach(var f in supportedFormats)fileFilter.Items.Add(f.Filter);
            fileFilter.Items.Add(CadFormatPolicy.All);
            RestoreChoice(fileFilter,prefs.FileFilter);
            // Preserve a previously chosen file even after switching Revit versions.
            if(!string.IsNullOrWhiteSpace(prefs.FileName))SelectFilterForFile(prefs.FileName);
            fileFilter.SelectedIndexChanged+=(s,e)=>RefreshLocation();
            showAssets.CheckedChanged+=(s,e)=>RefreshLocation();'''),
('layout.Controls.Add(places,0,0);layout.Controls.Add(files,1,0);layout.Controls.Add(showAssets,1,1);','''var filterBar=new WF.TableLayoutPanel{Dock=WF.DockStyle.Fill,AutoSize=true,ColumnCount=1,RowCount=2,Margin=new WF.Padding(0)};
            filterBar.RowStyles.Add(new WF.RowStyle(WF.SizeType.AutoSize));filterBar.RowStyles.Add(new WF.RowStyle(WF.SizeType.AutoSize));
            var filterRow=new WF.TableLayoutPanel{Dock=WF.DockStyle.Fill,ColumnCount=2,AutoSize=true};
            filterRow.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Absolute,72));filterRow.ColumnStyles.Add(new WF.ColumnStyle(WF.SizeType.Percent,100));
            filterRow.Controls.Add(new WF.Label{Text="Files of type:",AutoSize=true,Anchor=WF.AnchorStyles.Left},0,0);filterRow.Controls.Add(fileFilter,1,0);
            filterBar.Controls.Add(filterRow,0,0);filterBar.Controls.Add(showAssets,0,1);
            layout.Controls.Add(places,0,0);layout.Controls.Add(files,1,0);layout.Controls.Add(filterBar,1,1);'''),
('void OpenPlace(string path){','''void SelectFilterForFile(string file){
            if(!CadFormatPolicy.Matches(file,(string)fileFilter.SelectedItem,supportedFormats))
                RestoreChoice(fileFilter,CadFormatPolicy.Find(file)!=null&&supportedFormats.Contains(CadFormatPolicy.Find(file))?CadFormatPolicy.Supported:CadFormatPolicy.All);
        }
        string FileIcon(FileChoice x){
            if(x.Drive)return "drive";if(x.Folder)return "folder";
            var ext=Path.GetExtension(x.FullPath).ToLowerInvariant();
            if(ext==".dwg")return "dwg";
            return CadFormatPolicy.Find(x.FullPath)!=null?"ext"+ext:"file";
        }
        static string DriveTitle(string path){
            string label="",fallback="Drive";
            try{
                var drive=new DriveInfo(path);
                switch(drive.DriveType){
                    case DriveType.Fixed:fallback="Local Disk";break;
                    case DriveType.Network:fallback="Network Drive";break;
                    case DriveType.Removable:fallback="Removable Disk";break;
                    case DriveType.CDRom:fallback="Optical Drive";break;
                }
                if(drive.IsReady)label=drive.VolumeLabel;
            }catch{}
            return CadFormatPolicy.DriveName(path,label,fallback);
        }
        void OpenPlace(string path){'''),
('x.Drive?"drive":x.Folder?"folder":"dwg"','FileIcon(x)'),
('x.Drive?"Drive":x.Folder?"File folder":"DWG drawing"','x.Drive?"Drive":x.Folder?"File folder":(CadFormatPolicy.Find(x.FullPath)?.Name??"File")'),
('bool assets=showAssets.Checked;','bool assets=showAssets.Checked;string filter=(string)fileFilter.SelectedItem;'),
('var dwgs=Directory.EnumerateFiles(path,"*.dwg").Where(x=>FileBrowserPolicy.IsDwg(x)&&!FileBrowserPolicy.IsTemporaryDwg(x)).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).Select(x=>new FileChoice{FullPath=x});','var dwgs=Directory.EnumerateFiles(path).Where(x=>CadFormatPolicy.Matches(x,filter,supportedFormats)&&(filter==CadFormatPolicy.All||!FileBrowserPolicy.IsTemporaryDwg(x))).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).Select(x=>new FileChoice{FullPath=x});'),
('No DWG files or folders here.','No matching files or folders here.'),
('Select a DWG or double-click a folder.','Select a CAD file or double-click a folder.'),
('FullPath=x,Folder=true,Drive=true','FullPath=x,Folder=true,Drive=true,DriveTitle=DriveTitle(x)')
])
edit("revit/BoundedBrowserLayout.cs",[
('new[]{colors,layers,units,position,target}','new[]{colors,layers,units,position,target,fileFilter}')
])
edit("tests/DepthRegression.csproj",[
('<Compile Include="../revit/FileBrowserPolicy.cs" Link="FileBrowserPolicy.cs"/>','<Compile Include="../revit/FileBrowserPolicy.cs" Link="FileBrowserPolicy.cs"/><Compile Include="../revit/CadFormatPolicy.cs" Link="CadFormatPolicy.cs"/>')
])
edit("tests/Program.cs",[
('a.FileName="FU-06.dwg";','a.FileName="FU-06.dwg";a.FileFilter="All files (*.*)";a.NativeViewOnly=false;'),
('b.Folder==a.Folder&&b.FileName==a.FileName&&','b.Folder==a.Folder&&b.FileName==a.FileName&&b.FileFilter==a.FileFilter&&b.NativeViewOnly==a.NativeViewOnly&&'),
('        TestImportPreferences();','''        TestImportPreferences();
        var formats=AP.Str.SmartImport.CadFormatPolicy.Formats;
        var step=AP.Str.SmartImport.CadFormatPolicy.Find("file.STPZ");
        Check(step!=null&&step.Options=="STEPImportOptions","STEP compressed extension");
        Check(AP.Str.SmartImport.CadFormatPolicy.Matches("file.DXF",AP.Str.SmartImport.CadFormatPolicy.Supported,formats),"DXF filter");
        Check(!AP.Str.SmartImport.CadFormatPolicy.Matches("file.txt",AP.Str.SmartImport.CadFormatPolicy.Supported,formats),"hide non-CAD");
        Check(AP.Str.SmartImport.CadFormatPolicy.Matches("file.txt",AP.Str.SmartImport.CadFormatPolicy.All,formats),"all files");
        Check(!AP.Str.SmartImport.CadFormatPolicy.Matches("file.step",AP.Str.SmartImport.CadFormatPolicy.Supported,formats.Where(x=>x!=step)),"unsupported host format excluded");
        Check(AP.Str.SmartImport.CadFormatPolicy.DriveName(@"D:\\","DATA","Local Disk")=="DATA (D:)","drive volume label");
''')
])
for file in ("BUILD_MSI.ps1","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.13.4" in s;p.write_text(s.replace("1.13.4","1.14.0"),encoding="utf-8")
print("Applied V1.14.0 native CAD formats and drive labels.")
