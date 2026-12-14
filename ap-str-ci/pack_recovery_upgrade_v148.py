from pathlib import Path
import sys
root=Path(sys.argv[1])
def edit(file,pairs):
    p=root/file;s=p.read_text(encoding="utf-8-sig")
    for old,new in pairs:
        assert s.count(old)==1,(file,old[:150],s.count(old))
        s=s.replace(old,new,1)
    p.write_text(s,encoding="utf-8")
def write(file,s):
    (root/file).write_text(s,encoding="utf-8")

# Synchronize actual loaded DLL labels, never infer from an MSI filename.
for name in ('Commands.cs','FrameExport.cs','DocumentGraphicExport.cs','NativeRegression.cs','ReplayCommand.cs','GraphicAuditCommand.cs'):
    p=root/'src'/name;s=p.read_text(encoding='utf-8-sig')
    s=s.replace('V1.12.5','"+ReleaseLabel+"').replace('AP-STR 1.11.1 full audit','AP-STR "+ReleaseLabel+" full audit')
    p.write_text(s,encoding='utf-8')
edit("src/Commands.cs",[
('Bind Xrefs first.");}', 'Bind Xrefs first. APXVERSION: actual loaded DLL path and version.");}')
])
write("src/ReleaseDiagnostics.cs",r'''using System;
using System.IO;
using Autodesk.AutoCAD.Runtime;
using App=Autodesk.AutoCAD.ApplicationServices.Application;
namespace AP.Str.XClip {
public partial class Entry {
    static string ReleaseLabel=>"V"+typeof(Entry).Assembly.GetName().Version.ToString(3);
    static string PackErrorPath(string path)=>path+".revit.error.log.txt";
    static string WritePackError(string path,System.Exception ex){
        string log=PackErrorPath(path);
        try{
            File.WriteAllText(log,ReleaseLabel+"\r\nUTC: "+DateTime.UtcNow.ToString("O")+"\r\nDWG: "+path+"\r\nDLL: "+typeof(Entry).Assembly.Location+"\r\n"+ex);
            return log;
        }catch(System.Exception logEx){return "Cannot write log beside DWG: "+logEx.Message;}
    }
    static void ShowPackResult(bool ready,string path,string detail){
        string message=(ready?"REVIT PACK READY":"REVIT PACK FAILED - saved DWG is preserved.")+"\nDWG: "+(path??"(none)")+"\n\n"+(detail??"");
        if(message.Length>1600)message=message.Substring(0,1600)+"...\nSee F2 for details.";
        System.Windows.Forms.MessageBox.Show(message,"AP-STR "+ReleaseLabel+" | Revit Pack",System.Windows.Forms.MessageBoxButtons.OK,ready?System.Windows.Forms.MessageBoxIcon.Information:System.Windows.Forms.MessageBoxIcon.Warning);
    }
    [CommandMethod("APXVERSION")]
    public void LoadedVersion(){
        var doc=App.DocumentManager.MdiActiveDocument;if(doc==null)return;
        var a=typeof(Entry).Assembly;
        string detail="\nAP-STR loaded "+ReleaseLabel+"\nAssembly: "+a.FullName+"\nDLL: "+a.Location;
        try{detail+="\nFile version: "+System.Diagnostics.FileVersionInfo.GetVersionInfo(a.Location).FileVersion+"\nSHA-256: "+ReplayHash(a.Location);}catch(System.Exception ex){detail+="\nDLL diagnostic unavailable: "+ex.Message;}
        doc.Editor.WriteMessage(detail+"\nDWG: "+doc.Name+"\n");
    }
}
}
''')
write("src/PackIntegrity.cs",r'''using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Xml.Linq;
namespace AP.Str.XClip {
internal static class PackIntegrity {
    internal static string Hash(string file){
        using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
    }
    static string Attr(XElement e,string name)=>(string)e.Attribute(name)??throw new InvalidDataException("Missing manifest attribute: "+name);
    static string Child(string parent,string name){
        if(string.IsNullOrWhiteSpace(name)||name=="."||name==".."||name!=Path.GetFileName(name)||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0)throw new InvalidDataException("Invalid pack path: "+name);
        return Path.Combine(parent,name);
    }
    static void Verify(string path,string expected,string kind){
        if(!File.Exists(path))throw new FileNotFoundException(kind+" file missing",path);
        string actual=Hash(path);
        if(!string.Equals(actual,expected,StringComparison.OrdinalIgnoreCase))throw new IOException(kind+" checksum mismatch.\nFile: "+path+"\nExpected: "+expected+"\nActual: "+actual);
    }
    internal static void VerifyPublished(string dwg,string manifest){
        string manifestHash=Hash(manifest);
        var root=XDocument.Load(manifest).Root;
        if(root==null||root.Name!="apxRevit"||Attr(root,"version")!="1")throw new InvalidDataException("Unsupported pack manifest.");
        string expected=Attr(root,"dwgSha256");
        Verify(dwg,expected,"Main DWG");
        string folder=Child(Path.GetDirectoryName(dwg),Attr(root,"folder"));
        string geometry=Attr(root,"geometry");
        if(geometry.Length>0)Verify(Child(folder,geometry),Attr(root,"geometrySha256"),"Geometry");
        else if(!string.Equals(expected,Attr(root,"geometrySha256"),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Main/geometry hash disagreement.");
        var images=root.Elements("image").ToArray();
        if(!int.TryParse(Attr(root,"count"),out int count)||count!=images.Length||count>1000)throw new InvalidDataException("Pack image count mismatch.");
        if(images.Length>0&&geometry.Length==0)throw new InvalidDataException("Image pack has no isolated geometry.");
        foreach(var image in images)Verify(Child(folder,Attr(image,"file")),Attr(image,"sha256"),"Image");
        Verify(dwg,expected,"Main DWG after verification");
        Verify(manifest,manifestHash,"Manifest after verification");
    }
}
}
''')

# Manual recovery works even when first packaging failed before a manifest existed.
p=root/"src/PackRefresh.cs";s=p.read_text(encoding="utf-8-sig")
s=s.replace('File.Exists(path+".apxrevit.xml"))refreshPending[d]=path;','(File.Exists(path+".apxrevit.xml")||File.Exists(PackErrorPath(path))))refreshPending[d]=path;')
s=s.replace("if(refreshRunning||refreshQueued!=null||pendingRevitJob!=null)return;","if(refreshRunning||refreshQueued!=null||pendingRevitJob!=null||frameSelectionActive)return;")
a=s.index('    [CommandMethod("APXPACKUPDATE",CommandFlags.Session)]')
s=s[:a]+r'''    [CommandMethod("APXPACKUPDATE",CommandFlags.Session)]
    public void RefreshCurrentPack(){
        var d=App.DocumentManager.MdiActiveDocument;if(d==null)return;
        string path=d.Name;
        if(!PackRefreshPolicy.IsCandidate(path)||!File.Exists(path)){
            ShowPackResult(false,null,"Save the current DWG first (QSAVE).");return;
        }
        if((Convert.ToInt32(App.GetSystemVariable("DBMOD"))&(1|4|32))!=0){
            ShowPackResult(false,path,"Unsaved drawing changes. QSAVE first, then Update pack.");return;
        }
        if(refreshRunning||pendingRevitJob!=null||frameSelectionActive){
            ShowPackResult(false,path,"Another AP-STR operation is active. Finish it before updating.");return;
        }
        refreshPending.Remove(d);
        if(ReferenceEquals(refreshQueued,d))refreshQueued=null;
        RefreshSavedPack(d,path,true);
    }
    static void RefreshSavedPack(Document d,string path,bool force){
        if(refreshRunning||pendingRevitJob!=null)return;
        refreshRunning=true;
        try{
            if(!PackRefreshPolicy.IsCandidate(path)||!File.Exists(path))throw new IOException("Saved DWG not available: "+path);
            if(!force){
                if((Convert.ToInt32(App.GetSystemVariable("DBMOD"))&(1|4|32))!=0){
                    d.Editor.WriteMessage("\nAP-STR: drawing changed after save; next QSAVE will refresh the package.");return;
                }
                if(!File.Exists(path+".apxrevit.xml")&&!File.Exists(PackErrorPath(path)))return;
                try{PackIntegrity.VerifyPublished(path,path+".apxrevit.xml");return;}
                catch(SysException verifyError){d.Editor.WriteMessage("\nAP-STR: rebuilding stale or incomplete pack: "+verifyError.Message);}
            }
            d.Editor.WriteMessage("\nAP-STR "+ReleaseLabel+": updating Revit Pack from saved DWG...");
            string result=BuildRevitPack(d,path);
            d.Editor.WriteMessage("\n"+result);
            if(force)ShowPackResult(true,path,result);
        }catch(SysException ex){
            string log=WritePackError(path,ex);
            try{d.Editor.WriteMessage("\nAP-STR: Revit Pack update failed: "+ex+"\nLog: "+log+"\nSaved DWG unchanged. Retry Update pack.");}catch(SysException){}
            if(force)try{ShowPackResult(false,path,ex.Message+"\nLog: "+log);}catch(SysException){}
        }finally{refreshRunning=false;}
    }
}
}
'''
assert "frameSelectionActive" in s and "File.Exists(PackErrorPath(path))" in s
p.write_text(s,encoding="utf-8")

edit("src/RevitPack.cs",[
('try {report+="\\n"+BuildRevitPack(original,output);}', 'bool packReady=false;\n        try {report+="\\n"+BuildRevitPack(original,output);packReady=true;}'),
('catch(SysException ex) {report+="\\nWARNING: DWG saved; Revit image package FAILED: "+ex.Message;try{File.WriteAllText(output+".revit.error.log.txt",ex.ToString());}catch(SysException){}}',
 'catch(SysException ex) {report+="\\nDWG saved; Revit Pack FAILED: "+ex.Message+"\\nLog: "+WritePackError(output,ex);}'),
('ShowExportResult(true,output,report);\n    }\n    sealed class GraphicItem','ShowPackResult(packReady,output,report);\n    }\n    sealed class GraphicItem'),
('Document work=null;bool committed=false;','string stage="create snapshot";string activeImage="";string rawPlot=null;\n        Document work=null;bool committed=false;'),
('work=docs.Open(copy,false);docs.MdiActiveDocument=work;','stage="open native snapshot";work=docs.Open(copy,false);docs.MdiActiveDocument=work;'),
('HostApplicationServices.WorkingDatabase=db;work.Editor.Regen();OleBounds.Prepare(db,true);\n                ObjectId modelId=SymbolUtilityServices.GetBlockModelSpaceId(db);string layoutName;',
'''HostApplicationServices.WorkingDatabase=db;
                ObjectId modelId=SymbolUtilityServices.GetBlockModelSpaceId(db);string layoutName;
                // Activate Model before resolving OLE extents or setting plot views.
                stage="activate model layout";
                using(var layoutTx=db.TransactionManager.StartTransaction()){
                    var model=(BlockTableRecord)layoutTx.GetObject(modelId,OpenMode.ForRead);
                    layoutName=((Layout)layoutTx.GetObject(model.LayoutId,OpenMode.ForRead)).LayoutName;layoutTx.Commit();
                }
                LayoutManager.Current.CurrentLayout=layoutName;
                work.Editor.Regen();stage="resolve native graphic bounds";OleBounds.Prepare(db,true);'''),
('var inv=GraphicAssets.Scan(db,tr);','stage="audit graphic inventory";var inv=GraphicAssets.Scan(db,tr);'),
('var x=GraphicAssets.Bounds(e,db);','stage="resolve image bounds";activeImage=e.Handle.ToString()+" "+e.GetType().Name+" layer="+e.Layer;var x=GraphicAssets.Bounds(e,db);'),
('if(inv.Counts.Values.Sum()!=remove.Count)throw new InvalidOperationException("Nested graphics detected. This release does not flatten nested image instances; no incomplete Revit package published.");',
 'if(inv.Counts.Values.Sum()!=remove.Count)throw new InvalidOperationException("Nested graphics detected: "+inv.Summary()+"; top-level graphics="+remove.Count+". Flatten or relocate nested images in CAD; no incomplete package published.");'),
('units=db.Insunits.ToString();','activeImage="";stage="read units";units=db.Insunits.ToString();'),
('LayoutManager.Current.CurrentLayout=layoutName;\n                    oldQuality=', 'stage="configure plot variables";\n                    oldQuality='),
('int i=0;\n                    foreach(var graphic in graphics) {',
'''// Calibration must not depend on the state of layer 0 in the user's DWG.
                    ObjectId calibrationLayer;
                    using(var tx=db.TransactionManager.StartTransaction()){
                        var layers=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForWrite);
                        var layer=new LayerTableRecord{Name="APX_PLOT_CAL_"+token.Substring(0,12)};
                        calibrationLayer=layers.Add(layer);tx.AddNewlyCreatedDBObject(layer,true);tx.Commit();
                    }
                    int i=0;
                    foreach(var graphic in graphics) {
                        activeImage=graphic.Handle+" "+graphic.Kind+" layer="+graphic.Layer;
                        stage="recover original image";'''),
('marks.Add(AddMark(db,tr,model,p0,s,255,0,255));marks.Add(AddMark(db,tr,model,p1,s,0,255,255));marks.Add(AddMark(db,tr,model,p2,s,255,255,0));',
 'marks.Add(AddMark(db,tr,model,calibrationLayer,p0,s,255,0,255));marks.Add(AddMark(db,tr,model,calibrationLayer,p1,s,0,255,255));marks.Add(AddMark(db,tr,model,calibrationLayer,p2,s,255,255,0));'),
('work.Editor.Regen();string raw=Path.Combine(folder,"raw_"+i+".png");\n                        RenderGraphic(work,modelId,raw,p0,p1,p2,s);\n                        CropGraphic(raw,file,x,p0,p1,p2,s);File.Delete(raw);',
'''// Native plot drivers may reject long project/output paths. Use a short
                        // unique local plot path; verified images still publish next to DWG.
                        work.Editor.Regen();rawPlot=Path.Combine(Path.GetTempPath(),"APX_PLOT_"+Guid.NewGuid().ToString("N")+".png");
                        stage="render PNG";RenderGraphic(work,modelId,rawPlot,p0,p1,p2,s);
                        stage="calibrate and crop PNG";CropGraphic(rawPlot,file,x,p0,p1,p2,s);
                        DeleteWorkFile(rawPlot);rawPlot=null;'''),
('if(graphic.Kind=="Ole2Frame") {','stage="recover verified OLE pixels";if(graphic.Kind=="Ole2Frame") {'),
('name=Path.GetFileName(file);int pixelsX,pixelsY;','stage="verify image file";name=Path.GetFileName(file);int pixelsX,pixelsY;'),
('// Remove graphics only in the disposable copy. Main output DWG still contains them.','activeImage="";stage="prepare isolated geometry";\n                    // Remove graphics only in the disposable copy. Main output DWG still contains them.'),
('if(geometry.Length>0){work.CloseAndSave(geometry);work=null;}','stage="save isolated geometry";if(geometry.Length>0){work.CloseAndSave(geometry);work=null;}'),
('new XDocument(root).Save(staging);if(File.Exists(manifest))File.Replace(staging,manifest,null);else File.Move(staging,manifest);committed=true;',
'''stage="verify staged pack";new XDocument(root).Save(staging);
            PackIntegrity.VerifyPublished(output,staging);
            stage="publish manifest";
            if(File.Exists(manifest))File.Replace(staging,manifest,null);else File.Move(staging,manifest);
            committed=true;
            stage="verify published pack";PackIntegrity.VerifyPublished(output,manifest);'''),
('        } finally {\n            RestorePlotVars','        } catch(SysException ex){\n            throw new IOException("Revit Pack stage: "+stage+(activeImage.Length==0?"":" | image "+activeImage)+" | "+ex.Message,ex);\n        } finally {\n            if(rawPlot!=null){DeleteWorkFile(rawPlot);DeleteWorkFile(rawPlot+".png");}\n            RestorePlotVars'),
('static ObjectId AddMark(Database db,Transaction tr,BlockTableRecord model,Point3d p,','static ObjectId AddMark(Database db,Transaction tr,BlockTableRecord model,ObjectId calibrationLayer,Point3d p,'),
('e.SetDatabaseDefaults(db);e.LayerId=db.LayerZero;','e.SetDatabaseDefaults(db);e.LayerId=calibrationLayer;')
])
edit("revit/SmartImport.cs",[
('if(!string.Equals(Hash(dwg),Attr(root,"dwgSha256"),StringComparison.OrdinalIgnoreCase))\n                throw new IOException("DWG was edited after Revit Pack creation. In AutoCAD open this DWG, QSAVE and wait for REVIT PACK READY, or run Update pack (APXPACKUPDATE). Then Refresh and Import. Stale geometry/images were not imported.");',
'''string expected=Attr(root,"dwgSha256"),actual=Hash(dwg);
            if(!string.Equals(actual,expected,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Revit Pack stale: open this DWG in AutoCAD, save and click Update pack. Wait for REVIT PACK READY, then Refresh. If it fails, send the .dwg.revit.error.log.txt beside the DWG.\\nDWG: "+dwg+"\\nExpected: "+expected+"\\nActual: "+actual);''')
])
# Failed first exports must not silently become ordinary DWG imports.
edit("revit/ImportSettings.cs",[
('if(!FileBrowserPolicy.IsDwg(Dwg)||!File.Exists(Dwg+".apxrevit.xml")){',
'''if(FileBrowserPolicy.IsDwg(Dwg)&&!File.Exists(Dwg+".apxrevit.xml")&&File.Exists(Dwg+".revit.error.log.txt")){
                summary.Text=Path.GetFileName(Dwg)+"\\r\\nRevit Pack creation failed.";
                SetStatus("Open DWG in AutoCAD and click Update pack. See .dwg.revit.error.log.txt.",true);UpdateLayers();UpdateImport();return;
            }
            if(!FileBrowserPolicy.IsDwg(Dwg)||!File.Exists(Dwg+".apxrevit.xml")){''')
])
edit("revit/NativeCadImport.cs",[
('if(FileBrowserPolicy.IsDwg(path)&&File.Exists(path+".apxrevit.xml"))throw new InvalidOperationException("A Revit Pack appeared after selection. Reopen Smart CAD Import to preserve its images.");',
 'if(FileBrowserPolicy.IsDwg(path)&&(File.Exists(path+".apxrevit.xml")||File.Exists(path+".revit.error.log.txt")))throw new InvalidOperationException("Revit Pack or pack failure log appeared after selection. Reopen Smart CAD Import to avoid omitting images.");')
])
edit("PackageContents.xml",[
('<Command Global="APXHELP" Local="APXHELP"/>','<Command Global="APXHELP" Local="APXHELP"/><Command Global="APXVERSION" Local="APXVERSION"/>')
])
for name in ("BUILD_MSI.ps1","src/AP.Str.XClip.csproj","revit/AP.Str.SmartImport.csproj"):
    p=root/name;s=p.read_text(encoding="utf-8-sig");assert "1.14.5" in s;p.write_text(s.replace("1.14.5","1.14.8"),encoding="utf-8")

# Preserve the upgrade code and transaction schedule. Replace the exact old root
# DLL from script installs. Never remove shared folders, preferences or DWG files.
edit("BUILD_MSI.ps1",[
("if($kind -eq 'AutoCAD'){$dest=Join-Path $stage",'''$actualVersion=[System.Diagnostics.FileVersionInfo]::GetVersionInfo($bin).FileVersion
        if($actualVersion -notin @($release,($release+'.0'))){throw "Unexpected DLL version: $kind $year actual=$actualVersion expected=$release"}
        Write-Host "VERIFIED DLL VERSION: $kind $year $actualVersion"
        if($kind -eq 'AutoCAD'){$dest=Join-Path $stage'''),
("    # MSI removes directories only when empty;",'''    # The original CMD installer put a single DLL directly under Contents.
    # Remove only that exact unused path on FULL upgrade, in the MSI transaction.
    if($profile -eq 'FULL'){
        $legacyContents='Autodesk\\ApplicationPlugins\\AP_STR_XClipCleaner.bundle\\Contents'
        if(!$dirNodes.ContainsKey($legacyContents)){throw 'Legacy cleanup directory missing.'}
        $legacyDir=$dirNodes[$legacyContents].GetAttribute('Id')
        $null=Add-Xml $cleanupComponent 'RemoveFile' @{Id='RemoveLegacyXClipRootDll';Directory=$legacyDir;Name='AP.Str.XClip.dll';On='install'}
    }
    # MSI removes directories only when empty;''')
])
edit("tests/DepthRegression.csproj",[
('<Compile Include="../src/ReplayCase.cs" Link="ReplayCase.cs"/>','<Compile Include="../src/ReplayCase.cs" Link="ReplayCase.cs"/><Compile Include="../src/PackIntegrity.cs" Link="PackIntegrity.cs"/>')
])
edit("tests/Program.cs",[
('        TestImportPreferences();','        TestImportPreferences();\n        TestPublishedPackIntegrity();'),
('    static void TestImportPreferences()',r'''    static void TestPublishedPackIntegrity(){
        string dir=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"APX-integrity-"+Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(dir);
        try{
            string dwg=System.IO.Path.Combine(dir,"FU-07 & FU-11.dwg"),manifest=dwg+".apxrevit.xml",assets=System.IO.Path.Combine(dir,"assets");
            System.IO.Directory.CreateDirectory(assets);
            string geom=System.IO.Path.Combine(assets,"geometry.dwg"),image=System.IO.Path.Combine(assets,"image.png");
            System.IO.File.WriteAllText(dwg,"main");System.IO.File.WriteAllText(geom,"geometry");System.IO.File.WriteAllText(image,"image");
            var r=new System.Xml.Linq.XElement("apxRevit",new System.Xml.Linq.XAttribute("version","1"),new System.Xml.Linq.XAttribute("dwgSha256",AP.Str.XClip.PackIntegrity.Hash(dwg)),new System.Xml.Linq.XAttribute("folder","assets"),new System.Xml.Linq.XAttribute("geometry","geometry.dwg"),new System.Xml.Linq.XAttribute("geometrySha256",AP.Str.XClip.PackIntegrity.Hash(geom)),new System.Xml.Linq.XAttribute("count",1),new System.Xml.Linq.XElement("image",new System.Xml.Linq.XAttribute("file","image.png"),new System.Xml.Linq.XAttribute("sha256",AP.Str.XClip.PackIntegrity.Hash(image))));
            r.Save(manifest);AP.Str.XClip.PackIntegrity.VerifyPublished(dwg,manifest);
            foreach(string f in new[]{dwg,geom,image}){
                string saved=System.IO.File.ReadAllText(f);System.IO.File.AppendAllText(f,"edited");bool rejected=false;
                try{AP.Str.XClip.PackIntegrity.VerifyPublished(dwg,manifest);}catch(System.IO.IOException){rejected=true;}
                Check(rejected,"modified pack member must fail: "+System.IO.Path.GetFileName(f));System.IO.File.WriteAllText(f,saved);
            }
            System.IO.File.Delete(image);bool missing=false;try{AP.Str.XClip.PackIntegrity.VerifyPublished(dwg,manifest);}catch(System.IO.IOException){missing=true;}Check(missing,"missing image must fail");
        }finally{System.IO.Directory.Delete(dir,true);}
    }
    static void TestImportPreferences()''')
])
print("Applied V1.14.8: version diagnostics, pack recovery, strict publication, independent calibration, legacy MSI migration.")
