from pathlib import Path
import sys
root=Path(sys.argv[1])
def edit(file,pairs):
    p=root/file;s=p.read_text(encoding="utf-8-sig")
    for old,new in pairs:
        assert s.count(old)==1,(file,old[:150],s.count(old))
        s=s.replace(old,new,1)
    p.write_text(s,encoding="utf-8")

(root/"src"/"FrameSelectionPolicy.cs").write_text(r'''using System;
using System.Collections.Generic;
using System.Linq;
namespace AP.Str.XClip {
internal static class FrameSelectionPolicy {
    // Preserve original candidate order; never accept roots outside the hard frame.
    internal static T[] Final<T>(IEnumerable<T> candidates,IEnumerable<T> confirmed){
        var keep=new HashSet<T>(confirmed);
        return candidates.Distinct().Where(keep.Contains).ToArray();
    }
}
}
''',encoding="utf-8")
(root/"src"/"FrameSelection.cs").write_text(r'''using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using App=Autodesk.AutoCAD.ApplicationServices.Application;
using SysException=System.Exception;
namespace AP.Str.XClip {
public partial class Entry {
    static bool frameSelectionActive;
    // Native SELECT (coroutine) lets AutoCAD own Shift, window/crossing,
    // zoom/pan, selection cycling, Remove/Add and Enter/Esc semantics.
    static async Task<ObjectId[]> RefineFrameSelection(Document doc,ObjectId[] candidates){
        if(candidates.Length==0)return candidates;
        if(frameSelectionActive)throw new InvalidOperationException("A frame selection is already active.");
        frameSelectionActive=true;
        var ed=doc.Editor;var allowed=new HashSet<ObjectId>(candidates);
        object pickadd=null;
        bool captured=false;
        ObjectId[] confirmed=null;
        void OnSelection(object sender,PromptSelectionResultEventArgs args){
            captured=true;
            var r=args.Result;
            confirmed=r.Status==PromptStatus.OK&&r.Value!=null?r.Value.GetObjectIds():null;
        }
        void OnAdded(object sender,SelectionAddedEventArgs args){
            // Remove newly selected roots outside the original crossing scope.
            for(int i=args.AddedObjects.Count-1;i>=0;i--)
                if(!allowed.Contains(args.AddedObjects[i].ObjectId))args.Remove(i);
        }
        try{
            pickadd=App.GetSystemVariable("PICKADD");
            App.SetSystemVariable("PICKADD",2);
            ed.SetImpliedSelection(new ObjectId[0]);
            ed.PromptedForSelection+=OnSelection;
            ed.SelectionAdded+=OnAdded;
            ed.WriteMessage("\nAPXF: "+candidates.Length+" objects in frame. SHIFT+click/window to remove; click to add back; Enter confirms; Esc cancels. Objects outside the original frame selection are ignored.");
            await ed.CommandAsync("_.SELECT");
            await ed.CommandAsync(SelectionSet.FromObjectIds(candidates),Editor.PauseToken);
            // Never substitute the initial set or an old Previous set on cancel.
            if(!ReferenceEquals(App.DocumentManager.MdiActiveDocument,doc))return null;
            if(!captured)throw new InvalidOperationException("AutoCAD did not return a confirmed selection. Export cancelled; retry.");
            if(confirmed==null)return null;
            return FrameSelectionPolicy.Final(candidates,confirmed);
        }catch(Autodesk.AutoCAD.Runtime.Exception ex){
            if(ex.ErrorStatus==ErrorStatus.UserBreak)return null;
            throw;
        }finally{
            ed.PromptedForSelection-=OnSelection;ed.SelectionAdded-=OnAdded;
            try{ed.SetImpliedSelection(new ObjectId[0]);}catch(SysException){}
            try{if(pickadd!=null)App.SetSystemVariable("PICKADD",pickadd);}catch(SysException){}
            frameSelectionActive=false;
        }
    }
}
}
''',encoding="utf-8")

edit("src/FrameExport.cs",[
('public void FrameAlias() { ExportFrame(); }','public async void FrameAlias() { await ExportFrameCore(false); }'),
('public void ExportFrame() { ExportFrameCore(false); }','public async void ExportFrame() { await ExportFrameCore(false); }'),
('public void RevitPackFrame() { ExportFrameCore(true); }','public async void RevitPackFrame() { await ExportFrameCore(true); }'),
('void ExportFrameCore(bool revitPack) {','async System.Threading.Tasks.Task ExportFrameCore(bool revitPack) {'),
('using(var tr=doc.Database.TransactionManager.StartTransaction()){ids=GraphicAssets.Supplement(doc.Database,tr,ids,frame,selectionNotes);liveRequired=GraphicAssets.RequiredRoots(doc.Database,tr,ids,frame);hasOle=GraphicAssets.Scan(doc.Database,tr,ids).Counts.Keys.Any(k=>k.IndexOf("Ole",StringComparison.OrdinalIgnoreCase)>=0);tr.Commit();}',
'''using(var tr=doc.Database.TransactionManager.StartTransaction()){
                ids=GraphicAssets.Supplement(doc.Database,tr,ids,frame,selectionNotes);tr.Commit();
            }
            int initialCount=ids.Length;
            if(initialCount>0){
                var refined=await RefineFrameSelection(doc,ids);
                if(refined==null){ed.WriteMessage("\\nAPXF: selection cancelled. No output written.");return;}
                ids=refined;
                ed.WriteMessage("\\nAPXF selection: "+ids.Length+" kept; "+(initialCount-ids.Length)+" excluded.");
            }
            using(var tr=doc.Database.TransactionManager.StartTransaction()){
                liveRequired=GraphicAssets.RequiredRoots(doc.Database,tr,ids,frame);
                hasOle=GraphicAssets.Scan(doc.Database,tr,ids).Counts.Keys.Any(k=>k.IndexOf("Ole",StringComparison.OrdinalIgnoreCase)>=0);
                tr.Commit();
            }'''),
('QueueDocumentGraphicExport(doc,input,dialog.FileName,handles,frame,origin,overwrite,activePaths,liveRequired);','QueueDocumentGraphicExport(doc,input,dialog.FileName,handles,frame,origin,overwrite,activePaths,liveRequired,true);'),
('ProcessFrame(input,dialog.FileName,handles,frame,origin,overwrite,activePaths,liveRequired);','ProcessFrame(input,dialog.FileName,handles,frame,origin,overwrite,activePaths,liveRequired,true);'),
('Dictionary<long,string> liveRequired,List<string> notes) {','Dictionary<long,string> liveRequired,List<string> notes,bool selectionFinal=false) {'),
('var fieldRoots=GraphicAssets.Supplement(source,tr,handles.Distinct().Select(h=>source.GetObjectId(false,new Handle(h),0)),frame,notes);','''var requested=handles.Distinct().Select(h=>source.GetObjectId(false,new Handle(h),0)).ToArray();
                        var fieldRoots=selectionFinal?requested:GraphicAssets.Supplement(source,tr,requested,frame,notes);
                        if(selectionFinal)notes.Add("Confirmed frame selection locked: "+fieldRoots.Length+" roots; graphic supplementation disabled after user confirmation.");'''),
('Dictionary<long,string> liveRequired=null) {','Dictionary<long,string> liveRequired=null,bool selectionFinal=false) {'),
('CropFrame(source,handles,frame,input,liveActivePaths,liveRequired,notes);','CropFrame(source,handles,frame,input,liveActivePaths,liveRequired,notes,selectionFinal);')
])
edit("src/DocumentGraphicExport.cs",[
('internal bool Overwrite;','internal bool Overwrite,SelectionFinal;'),
('Dictionary<long,string> required) {','Dictionary<long,string> required,bool selectionFinal=false) {'),
('Paths=paths,Required=required,OleRects=oleRects','Paths=paths,Required=required,SelectionFinal=selectionFinal,OleRects=oleRects'),
('CropFrame(db,job.Handles,job.Frame,job.Input,job.Paths,job.Required,notes);','CropFrame(db,job.Handles,job.Frame,job.Input,job.Paths,job.Required,notes,job.SelectionFinal);')
])
edit("src/GraphicNativeTest.cs",[
('return "GRAPHIC NATIVE PASS: selection supplement, WBLOCK, relocation, saved image reference and original PNG checksum. Visual import into Revit still required.\\n"+result;',
'''string excludedOutput=Path.Combine(folder,"GRAPHIC_EXCLUDED.dwg");
        ProcessFrame(input,excludedOutput,handles,frame,new Point3d(5,5,0),false,null,null,true);
        using(var excludedDb=new Database(false,true)){
            excludedDb.ReadDwgFile(excludedOutput,FileOpenMode.OpenForReadAndAllShare,false,null);excludedDb.CloseInput(true);
            using(var tx=excludedDb.TransactionManager.StartTransaction()){
                if(GraphicAssets.Scan(excludedDb,tx).Counts.Count!=0||CountModelEntities(excludedDb,tx)!=1)
                    throw new InvalidOperationException("An intentionally excluded raster returned to the exported frame.");
                tx.Commit();
            }
        }
        if(ReplayHash(input)!=before)throw new IOException("Source changed during exclusion regression.");
        return "GRAPHIC NATIVE PASS: selection supplement, explicit raster exclusion, WBLOCK, relocation, saved image reference and original PNG checksum. Visual import into Revit still required.\\n"+result;''')
])
edit("src/Commands.cs",[
('APXF: pick two corners then origin (Enter keeps WCS);','APXF: pick two corners, Shift-remove unwanted roots, Enter confirms, then origin (Enter keeps WCS);')
])
edit("tests/DepthRegression.csproj",[
('<Compile Include="../src/ReplayCase.cs" Link="ReplayCase.cs"/>','<Compile Include="../src/ReplayCase.cs" Link="ReplayCase.cs"/><Compile Include="../src/FrameSelectionPolicy.cs" Link="FrameSelectionPolicy.cs"/>')
])
edit("tests/Program.cs",[
('        TestImportPreferences();','''        TestImportPreferences();
        Check(AP.Str.XClip.FrameSelectionPolicy.Final(new long[]{10,20,30,20},new long[]{30,10,999}).SequenceEqual(new long[]{10,30}),"frame final selection excludes outside and removed handles");
        Check(AP.Str.XClip.FrameSelectionPolicy.Final(new long[]{10,20},new long[0]).Length==0,"empty confirmation does not restore candidates");
        Check(AP.Str.XClip.FrameSelectionPolicy.Final(new long[]{10,20,30},new long[]{10,20,30}).Length==3,"keep entire frame");
        Check(AP.Str.XClip.FrameSelectionPolicy.Final(new long[]{10,20,30},new long[]{20}).SequenceEqual(new long[]{20}),"only reselected root retained");
''')
])
for file in ("BUILD_MSI.ps1","revit/AP.Str.SmartImport.csproj","src/AP.Str.XClip.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.14.4" in s;p.write_text(s.replace("1.14.4","1.14.5"),encoding="utf-8")
print("Applied V1.14.5 editable frame selection, frozen root scope, raster exclusion regression.")
