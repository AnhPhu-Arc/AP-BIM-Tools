"""V1.15.7: preserve clone and clipped solid draw order; read-only DWG hatch audit."""
from pathlib import Path
import sys
root=Path(sys.argv[1])
def edit(file,pairs):
    p=root/file;s=p.read_text(encoding="utf-8-sig")
    for old,new in pairs:
        assert s.count(old)==1,(file,old[:160],s.count(old))
        s=s.replace(old,new,1)
    p.write_text(s,encoding="utf-8")

# Preserve actual source SORTENTS order, not BlockTableRecord iteration order.
# Strictly verify clone mapping before processing any crossing entities.
edit("src/Commands.cs",[
    ('        foreach(ObjectId e in dest.Cast<ObjectId>().ToArray()){',
     '''        // The native deep clone copies entities, not necessarily the owner draw-order table.
        // A solid foreground/background swap can visually erase a valid hatch.
        RestoreClonedHatchOrder(rec,dest,sourceHandles);
        foreach(ObjectId e in dest.Cast<ObjectId>().ToArray()){'''),
    ('        foreach(var indexes in new[]{new[]{0,1,2},new[]{1,3,2}}){',
     '''        var replacementIds=new ObjectIdCollection();
        foreach(var indexes in new[]{new[]{0,1,2},new[]{1,3,2}}){'''),
    ('var piece=new Solid(a,b,c,c);piece.SetPropertiesFrom(solid);Append(piece,owner);',
     'var piece=new Solid(a,b,c,c);piece.SetPropertiesFrom(solid);Append(piece,owner);replacementIds.Add(piece.ObjectId);'),
    ('        }RemoveEntity(solid);Split++;',
     '''        }
        if(replacementIds.Count>0){
            var order=Read<DrawOrderTable>(owner.DrawOrderTableId);
            if(!order.IsWriteEnabled)order.UpgradeOpen();
            order.MoveBelow(replacementIds,solid.ObjectId);
        }
        RemoveEntity(solid);Split++;''')
])
(root/"src"/"HatchDrawOrder.cs").write_text(r'''using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
namespace AP.Str.XClip {
internal sealed partial class Cleaner {
    void RestoreClonedHatchOrder(BlockTableRecord source,BlockTableRecord target,Dictionary<ObjectId,string> handles){
        // Restrict the new native reorder to definitions containing fills.
        if(!source.Cast<ObjectId>().Any(id=>!id.IsErased&&(Read<Entity>(id) is Hatch||Read<Entity>(id) is Solid||Read<Entity>(id) is Wipeout)))return;
        if(handles.Count==0)return;
        var map=handles.ToDictionary(p=>p.Value,p=>p.Key,StringComparer.OrdinalIgnoreCase);
        var sourceOrder=Read<DrawOrderTable>(source.DrawOrderTableId).GetFullDrawOrder(0).Cast<ObjectId>().Where(id=>!id.IsErased).ToArray();
        var desired=sourceOrder.Select(id=>map[id.Handle.ToString()]).ToArray();
        if(desired.Length!=handles.Count||desired.Distinct().Count()!=handles.Count)
            throw new InvalidOperationException("Hatch/solid clone draw-order mapping is incomplete: "+source.Name);
        var order=Read<DrawOrderTable>(target.DrawOrderTableId);
        var current=order.GetFullDrawOrder(0).Cast<ObjectId>().Where(id=>!id.IsErased).ToArray();
        if(!current.SequenceEqual(desired)){
            if(!order.IsWriteEnabled)order.UpgradeOpen();
            order.SetRelativeDrawOrder(new ObjectIdCollection(desired));
        }
        if(!order.GetFullDrawOrder(0).Cast<ObjectId>().Where(id=>!id.IsErased).SequenceEqual(desired))
            throw new InvalidOperationException("Hatch/solid clone draw-order verification failed: "+source.Name);
        HatchNotes.Add("Hatch draw order preserved: "+source.Name+"; "+desired.Length+" entities.");
    }
}
}
''',encoding="utf-8")
# An empty native vector result is not sufficient evidence that the original
# visible hatch should be erased. Fall through to the existing region path.
edit("src/HatchClip.cs",[
    ('            // Validate output geometry and all mask subintervals before append.',
     '''            if(output.Count==0){diagnostic="No retained native strokes; require region validation before removing the hatch.";return false;}
            // Validate output geometry and all mask subintervals before append.''')
])
# Explicit read-only diagnostic command. Report all reachable definitions, not
# unused block definitions. Reports are generated only on user request.
(root/"src"/"HatchAuditCommand.cs").write_text(r'''using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using App=Autodesk.AutoCAD.ApplicationServices.Application;
namespace AP.Str.XClip {
public partial class Entry {
    [CommandMethod("APXHATCHAUDIT")]
    public void HatchAudit(){
        var doc=App.DocumentManager.MdiActiveDocument;if(doc==null)return;
        try{
            var db=doc.Database;
            var rows=new List<string>{"AP-STR "+ReleaseLabel+" HATCH AUDIT","DWG: "+doc.Name,"FILLMODE: "+App.GetSystemVariable("FILLMODE"),"SORTENTS: "+App.GetSystemVariable("SORTENTS")};
            using(var tx=db.TransactionManager.StartTransaction()){
                var seen=new HashSet<ObjectId>();
                AuditHatchOwner(tx,SymbolUtilityServices.GetBlockModelSpaceId(db),seen,rows,0);
                tx.Commit();
            }
            string path=doc.Name+".apxhatch.audit.txt";
            if(!Path.IsPathRooted(path))path=Path.Combine(Path.GetTempPath(),Path.GetFileName(path));
            File.WriteAllLines(path,rows,System.Text.Encoding.UTF8);
            doc.Editor.WriteMessage("\nHatch audit (read-only): "+path+"; "+rows.Count+" rows.");
        }catch(System.Exception ex){doc.Editor.WriteMessage("\nAPXHATCHAUDIT failed: "+ex.Message);}
    }
    static void AuditHatchOwner(Transaction tx,ObjectId owner,HashSet<ObjectId> seen,List<string> rows,int depth){
        if(depth>64||seen.Count>20000||rows.Count>100000)throw new InvalidOperationException("Hatch audit budget exceeded.");
        if(!seen.Add(owner))return;
        var b=(BlockTableRecord)tx.GetObject(owner,OpenMode.ForRead);
        if(b.IsFromExternalReference||b.IsDependent)return;
        var sort=(DrawOrderTable)tx.GetObject(b.DrawOrderTableId,OpenMode.ForRead);
        var ordered=sort.GetFullDrawOrder(0).Cast<ObjectId>().Where(id=>!id.IsErased).ToArray();
        int hatch=0,solid=0,points=0,lines=0;
        for(int i=0;i<ordered.Length;i++){
            var e=tx.GetObject(ordered[i],OpenMode.ForRead) as Entity;if(e==null)continue;
            if(e is Hatch h){
                hatch++;
                try{rows.Add("HATCH | owner="+b.Name+" | order="+i+" | handle="+h.Handle+" | layer="+h.Layer+" | visible="+h.Visible+" | pattern="+h.PatternName+" | gradient="+h.IsGradient+" | backgroundNone="+h.BackgroundColor.IsNone+" | scale="+h.PatternScale.ToString("R",CultureInfo.InvariantCulture)+" | angle="+h.PatternAngle.ToString("R",CultureInfo.InvariantCulture)+" | loops="+h.NumberOfLoops);}
                catch(System.Exception ex){rows.Add("HATCH | owner="+b.Name+" | handle="+h.Handle+" | read error="+ex.Message);}
            }else if(e is Solid){solid++;rows.Add("SOLID | owner="+b.Name+" | order="+i+" | handle="+e.Handle+" | layer="+e.Layer+" | visible="+e.Visible);}
            else if(e is DBPoint)points++;
            else if(e is Line)lines++;
            else if(e is BlockReference br)AuditHatchOwner(tx,br.BlockTableRecord,seen,rows,depth+1);
        }
        rows.Add("OWNER | "+b.Name+" | hatch="+hatch+" | solid="+solid+" | points="+points+" | lines="+lines+" | total="+ordered.Length);
    }
}
}
''',encoding="utf-8")
edit("PackageContents.xml",[
    ('<Command Global="APXHATCHTEST" Local="APXHATCHTEST"/>','<Command Global="APXHATCHTEST" Local="APXHATCHTEST"/><Command Global="APXHATCHAUDIT" Local="APXHATCHAUDIT"/>')
])
# Record a new engine identifier in sidecar; existing packs retain their
# original identifier for diagnostics. Do not modify the native import UI.
edit("src/RevitPack.cs",[
    ('new XAttribute("hatchEngine","1.15.6")','new XAttribute("hatchEngine","1.15.7")')
])
for file in ("BUILD_MSI.ps1","src/AP.Str.XClip.csproj","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.15.6" in s;p.write_text(s.replace("1.15.6","1.15.7"),encoding="utf-8")
print("Applied V1.15.7: verified fill draw-order mapping, clipped SOLID order, empty-stroke guard and read-only hatch audit.")
