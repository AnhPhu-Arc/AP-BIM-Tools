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

write("src/PackRefreshPolicy.cs",r'''using System;
using System.IO;
namespace AP.Str.XClip {
internal static class PackRefreshPolicy {
    internal static bool IsSave(string name){
        string n=(name??"").Trim().TrimStart('_','.');
        return n.Equals("QSAVE",StringComparison.OrdinalIgnoreCase)||n.Equals("SAVE",StringComparison.OrdinalIgnoreCase)||n.Equals("SAVEAS",StringComparison.OrdinalIgnoreCase);
    }
    internal static bool IsCandidate(string path){
        if(string.IsNullOrWhiteSpace(path)||!Path.IsPathRooted(path)||!string.Equals(Path.GetExtension(path),".dwg",StringComparison.OrdinalIgnoreCase))return false;
        string name=Path.GetFileName(path);
        return !name.StartsWith(".APX_REVIT_WORK_",StringComparison.OrdinalIgnoreCase)&&name.IndexOf("_APX_TMP_",StringComparison.OrdinalIgnoreCase)<0;
    }
    internal static bool NeedsRefresh(string expected,string actual){
        return string.IsNullOrWhiteSpace(expected)||string.IsNullOrWhiteSpace(actual)||!string.Equals(expected,actual,StringComparison.OrdinalIgnoreCase);
    }
}
}
''')
write("src/PackRefresh.cs",r'''using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using App=Autodesk.AutoCAD.ApplicationServices.Application;
using SysException=System.Exception;
namespace AP.Str.XClip {
public partial class Entry {
    static readonly HashSet<Document> refreshDocuments=new HashSet<Document>();
    static readonly Dictionary<Document,string> refreshPending=new Dictionary<Document,string>();
    static Document refreshQueued;
    static bool refreshRunning;
    void InitializePackRefresh(){
        var docs=App.DocumentManager;
        docs.DocumentCreated+=RefreshDocumentCreated;
        docs.DocumentToBeDestroyed+=RefreshDocumentClosing;
        foreach(Document d in docs)AttachPackRefresh(d);
    }
    void TerminatePackRefresh(){
        var docs=App.DocumentManager;
        docs.DocumentCreated-=RefreshDocumentCreated;docs.DocumentToBeDestroyed-=RefreshDocumentClosing;
        foreach(var d in refreshDocuments.ToArray())DetachPackRefresh(d);
        refreshPending.Clear();refreshQueued=null;
    }
    static void AttachPackRefresh(Document d){
        if(d!=null&&refreshDocuments.Add(d)){
            d.CommandEnded+=RefreshCommandEnded;
            d.CommandCancelled+=RefreshCommandAborted;
            d.CommandFailed+=RefreshCommandAborted;
        }
    }
    static void DetachPackRefresh(Document d){
        if(d!=null&&refreshDocuments.Remove(d)){
            d.CommandEnded-=RefreshCommandEnded;
            d.CommandCancelled-=RefreshCommandAborted;
            d.CommandFailed-=RefreshCommandAborted;
            refreshPending.Remove(d);
            if(ReferenceEquals(refreshQueued,d))refreshQueued=null;
        }
    }
    static void RefreshDocumentCreated(object sender,DocumentCollectionEventArgs e){AttachPackRefresh(e.Document);}
    static void RefreshDocumentClosing(object sender,DocumentCollectionEventArgs e){DetachPackRefresh(e.Document);}
    static void RefreshCommandAborted(object sender,CommandEventArgs e){
        if(string.Equals(e.GlobalCommandName,"APXPACKAUTO",StringComparison.OrdinalIgnoreCase)){
            var d=sender as Document;
            if(d!=null){refreshPending.Remove(d);if(ReferenceEquals(refreshQueued,d))refreshQueued=null;}
        }
    }
    static void RefreshCommandEnded(object sender,CommandEventArgs e){
        if(refreshRunning||!PackRefreshPolicy.IsSave(e.GlobalCommandName))return;
        var d=sender as Document;if(d==null)return;
        try{
            string path=d.Name;
            if(PackRefreshPolicy.IsCandidate(path)&&File.Exists(path+".apxrevit.xml"))refreshPending[d]=path;
        }catch(SysException){}
    }
    static void RefreshPackIdle(){
        if(refreshRunning||refreshQueued!=null||pendingRevitJob!=null)return;
        var d=App.DocumentManager.MdiActiveDocument;
        if(d==null||!refreshPending.ContainsKey(d)||!d.Editor.IsQuiescent)return;
        // Never open another document or plot from the save event itself.
        refreshQueued=d;
        try{d.SendStringToExecute("APXPACKAUTO ",true,false,false);}
        catch(SysException){refreshPending.Remove(d);refreshQueued=null;}
    }
    [CommandMethod("APXPACKAUTO",CommandFlags.Session)]
    public void AutoRefreshSavedPack(){
        var d=App.DocumentManager.MdiActiveDocument;
        if(!ReferenceEquals(d,refreshQueued)) {refreshQueued=null;return;}
        refreshQueued=null;
        if(d==null||!refreshPending.TryGetValue(d,out string path))return;
        refreshPending.Remove(d);
        if(!string.Equals(d.Name,path,StringComparison.OrdinalIgnoreCase))return;
        RefreshSavedPack(d,path,false);
    }
    [CommandMethod("APXPACKUPDATE",CommandFlags.Session)]
    public void RefreshCurrentPack(){
        var d=App.DocumentManager.MdiActiveDocument;if(d==null)return;
        string path=d.Name;
        if(!PackRefreshPolicy.IsCandidate(path)||!File.Exists(path+".apxrevit.xml")){
            d.Editor.WriteMessage("\nAP-STR: no existing Revit Pack for this drawing. Use APXREVITREPACK to create one.");return;
        }
        refreshPending.Remove(d);
        RefreshSavedPack(d,path,true);
    }
    static void RefreshSavedPack(Document d,string path,bool force){
        if(refreshRunning||pendingRevitJob!=null)return;
        refreshRunning=true;
        try{
            if(!PackRefreshPolicy.IsCandidate(path)||!File.Exists(path)||!File.Exists(path+".apxrevit.xml"))return;
            var manifest=XDocument.Load(path+".apxrevit.xml").Root;
            if(manifest==null||manifest.Name!="apxRevit"||(string)manifest.Attribute("version")!="1")throw new InvalidDataException("Invalid existing pack manifest. Run APXREVITREPACK.");
            if(!force&&!PackRefreshPolicy.NeedsRefresh((string)manifest.Attribute("dwgSha256"),ReplayHash(path)))return;
            d.Editor.WriteMessage("\nAP-STR: updating Revit Pack from saved DWG...");
            string result=BuildRevitPack(d,path);
            d.Editor.WriteMessage("\n"+result);
            if(force)ShowExportResult(true,path,result);
        }catch(SysException ex){
            // Atomic publication in BuildRevitPack leaves the previous manifest
            // intact on failure. Revit must continue to reject stale hashes.
            try{File.WriteAllText(path+".revit.error.log.txt",ex.ToString());}catch(SysException){}
            try{d.Editor.WriteMessage("\nAP-STR: Revit Pack update failed: "+ex.Message+"\nSaved DWG is unchanged. Retry APXPACKUPDATE.");}catch(SysException){}
            if(force)try{ShowExportResult(false,path,ex.Message);}catch(SysException){}
        }finally{refreshRunning=false;}
    }
}
}
''')
edit("src/Commands.cs",[
('public void Initialize() { App.Idle += Idle; }','public void Initialize() { App.Idle += Idle; InitializePackRefresh(); }'),
('public void Terminate() { App.Idle -= Idle; }','public void Terminate() { App.Idle -= Idle; TerminatePackRefresh(); }'),
('void Idle(object s,EventArgs e) { try { Ribbon(); } catch { /* manual APXRIBBON retries */ } }','void Idle(object s,EventArgs e) { try { Ribbon(); } catch { /* manual APXRIBBON retries */ } try{RefreshPackIdle();}catch(SysException){} }'),
('new[]{"Revit pack","APXREVITPACK","RevitPack"}','new[]{"Revit pack","APXREVITPACK","RevitPack"},new[]{"Update pack","APXPACKUPDATE","RevitPack"}'),
('APXREVITREPACK: regenerate package for a saved export.','APXREVITREPACK: regenerate package for a saved export; APXPACKUPDATE: update current saved pack. QSAVE automatically refreshes an existing pack.')
])
edit("revit/SmartImport.cs",[
('if(verifyFiles)Verify(dwg,Attr(root,"dwgSha256"));string folder=','''if(verifyFiles){
            if(!File.Exists(dwg))throw new FileNotFoundException("Main DWG is missing.",dwg);
            if(!string.Equals(Hash(dwg),Attr(root,"dwgSha256"),StringComparison.OrdinalIgnoreCase))
                throw new IOException("DWG was edited after Revit Pack creation. In AutoCAD open this DWG, QSAVE and wait for REVIT PACK READY, or run Update pack (APXPACKUPDATE). Then Refresh and Import. Stale geometry/images were not imported.");
        }string folder=''')
])
# Revit may be left open while a new immutable package is published. Refresh
# metadata on a manifest change rather than accepting stale layer selections.
edit("revit/ImportSettings.cs",[
('if(!string.Equals(previewHash,Hash(manifest),StringComparison.OrdinalIgnoreCase))throw new IOException("Package changed. Refresh and select the DWG again.");','if(!string.Equals(previewHash,Hash(manifest),StringComparison.OrdinalIgnoreCase)){ChooseFile();throw new IOException("Revit Pack was updated. Review the refreshed layers and settings, then click Import again.");}')
])
edit("tests/DepthRegression.csproj",[
('<Compile Include="../src/ReplayCase.cs" Link="ReplayCase.cs"/>','<Compile Include="../src/ReplayCase.cs" Link="ReplayCase.cs"/><Compile Include="../src/PackRefreshPolicy.cs" Link="PackRefreshPolicy.cs"/>')
])
edit("tests/Program.cs",[
('        TestImportPreferences();',r'''        TestImportPreferences();
        Check(AP.Str.XClip.PackRefreshPolicy.IsSave("_QSAVE")&&AP.Str.XClip.PackRefreshPolicy.IsSave("SAVEAS")&&!AP.Str.XClip.PackRefreshPolicy.IsSave("CLOSE"),"pack refresh explicit save commands");
        Check(AP.Str.XClip.PackRefreshPolicy.IsCandidate(@"D:\PROJECT\FU-15_REVIT_PACK.dwg")&&!AP.Str.XClip.PackRefreshPolicy.IsCandidate(@"D:\PROJECT\.APX_REVIT_WORK_abc.dwg")&&!AP.Str.XClip.PackRefreshPolicy.IsCandidate(@"D:\PROJECT\file_APX_TMP_abc.dwg"),"pack refresh excludes work files");
        Check(!AP.Str.XClip.PackRefreshPolicy.NeedsRefresh("ABC","abc")&&AP.Str.XClip.PackRefreshPolicy.NeedsRefresh("abc","def"),"pack freshness hashes");
''')
])
for file in ("BUILD_MSI.ps1","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.14.3" in s;p.write_text(s.replace("1.14.3","1.14.4"),encoding="utf-8")
edit("BUILD_MSI.ps1",[("$engine='1.12.5'","$engine='1.14.4'")])
edit("src/AP.Str.XClip.csproj",[("<Version>1.12.5</Version>","<Version>1.14.4</Version>")])
edit("PackageContents.xml",[
('<Command Global="APXREVITREPACK" Local="APXREVITREPACK"/>','<Command Global="APXREVITREPACK" Local="APXREVITREPACK"/><Command Global="APXPACKUPDATE" Local="APXPACKUPDATE"/><Command Global="APXPACKAUTO" Local="APXPACKAUTO"/>')
])
print("Applied V1.14.4 saved-DWG pack refresh, atomic publish and stale pack guidance.")
