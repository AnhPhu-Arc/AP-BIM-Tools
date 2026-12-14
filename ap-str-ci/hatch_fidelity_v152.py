from pathlib import Path
import sys
root=Path(sys.argv[1])
def edit(file,pairs):
    p=root/file;s=p.read_text(encoding="utf-8-sig")
    for old,new in pairs:
        assert s.count(old)==1,(file,old[:160],s.count(old))
        s=s.replace(old,new,1)
    p.write_text(s,encoding="utf-8")

# Reuse the existing native finite-stroke extraction, not a PAT approximation.
edit("src/HatchClip.cs",[
("    static List<Entity> PatternStrokes(Hatch h,bool evaluate){","    internal static List<Entity> PatternStrokes(Hatch h,bool evaluate){"),
("    static List<Entity> EvaluatedPatternStrokes(Hatch h){","    internal static List<Entity> EvaluatedPatternStrokes(Hatch h){")
])
(root/"src"/"RevitHatchFidelity.cs").write_text(r'''using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
namespace AP.Str.XClip {
internal sealed class RevitHatchReport {
    internal int Converted,Strokes,Preserved,Unconverted;
    internal readonly List<string> Notes=new List<string>();
    internal string Summary=>"Hatch fidelity: "+Converted+" pattern(s) converted to "+Strokes+" vector strokes; "+Preserved+" solid/gradient/background pattern(s) retained; "+Unconverted+" pattern(s) retained after safe fallback.";
}
internal static class RevitHatchFidelity {
    const int PerHatch=200000,Total=750000;
    static bool Finite(Point3d p)=>!double.IsNaN(p.X)&&!double.IsNaN(p.Y)&&!double.IsNaN(p.Z)&&!double.IsInfinity(p.X)&&!double.IsInfinity(p.Y)&&!double.IsInfinity(p.Z);
    static void Collect(Transaction tr,ObjectId owner,HashSet<ObjectId> visited,List<ObjectId> ids,int depth){
        if(depth>64)throw new InvalidOperationException("Hatch traversal nesting limit.");
        if(!visited.Add(owner))return;
        var block=(BlockTableRecord)tr.GetObject(owner,OpenMode.ForRead);
        if(block.IsFromExternalReference||block.IsDependent)return;
        foreach(ObjectId id in block){
            if(id.IsErased)continue;
            var entity=tr.GetObject(id,OpenMode.ForRead) as Entity;
            if(entity is Hatch)ids.Add(id);
            else if(entity is BlockReference b)Collect(tr,b.BlockTableRecord,visited,ids,depth+1);
            if(ids.Count>100000)throw new InvalidOperationException("Hatch traversal count limit.");
        }
    }
    internal static RevitHatchReport Apply(Database db,ObjectId modelId){
        var report=new RevitHatchReport();var ids=new List<ObjectId>();
        using(var tr=db.TransactionManager.StartTransaction()){
            Collect(tr,modelId,new HashSet<ObjectId>(),ids,0);tr.Commit();
        }
        foreach(var id in ids){
            List<Entity> strokes=null;string label=id.Handle.ToString();
            try{
                // A separate transaction guarantees rollback of a failed replacement,
                // including draw order and partially appended strokes.
                using(var tr=db.TransactionManager.StartTransaction()){
                    var h=(Hatch)tr.GetObject(id,OpenMode.ForRead);
                    label+=" "+h.PatternName;
                    if(string.Equals(h.PatternName,"SOLID",StringComparison.OrdinalIgnoreCase)||h.IsGradient||!h.BackgroundColor.IsNone){
                        report.Preserved++;tr.Commit();continue;
                    }
                    if(report.Strokes>=Total)throw new InvalidOperationException("Total vector budget reached.");
                    // Never infer bounds from guessed PAT values. Explode native evaluated
                    // pattern lines, including islands and cut boundaries.
                    var errors=new List<string>();
                    foreach(bool evaluate in new[]{false,true}){
                        try{strokes=Cleaner.PatternStrokes(h,evaluate);break;}
                        catch(System.Exception ex){errors.Add(ex.Message);}
                    }
                    if(strokes==null){
                        try{strokes=Cleaner.EvaluatedPatternStrokes(h);}
                        catch(System.Exception ex){errors.Add(ex.Message);}
                    }
                    if(strokes==null||strokes.Count==0)throw new InvalidOperationException("No native pattern strokes: "+string.Join(" | ",errors));
                    if(strokes.Count>PerHatch||report.Strokes+strokes.Count>Total)throw new InvalidOperationException("Vector count exceeds safety budget: "+strokes.Count);
                    // Revit may omit DBPoint/zero-length strokes. Preserve any such
                    // pattern instead of silently deleting its dots.
                    if(strokes.Any(e=>!(e is Line l)||!Finite(l.StartPoint)||!Finite(l.EndPoint)||l.Length<1e-9))
                        throw new InvalidOperationException("Pattern contains dots, degenerate or unsupported strokes; retained.");
                    var owner=(BlockTableRecord)tr.GetObject(h.OwnerId,OpenMode.ForWrite);
                    var order=(DrawOrderTable)tr.GetObject(owner.DrawOrderTableId,OpenMode.ForWrite);
                    var appended=new ObjectIdCollection();
                    foreach(var stroke in strokes){
                        stroke.Visible=h.Visible;
                        // Native hatch strokes represent pattern dashes already.
                        // Retain original layer/color/lineweight via SetPropertiesFrom.
                        stroke.LinetypeId=db.ContinuousLinetype;
                        owner.AppendEntity(stroke);tr.AddNewlyCreatedDBObject(stroke,true);appended.Add(stroke.ObjectId);
                    }
                    order.MoveBelow(appended,h.ObjectId);
                    if(!h.IsWriteEnabled)h.UpgradeOpen();h.Erase();
                    tr.Commit();
                    report.Converted++;report.Strokes+=strokes.Count;
                }
            }catch(System.Exception ex){
                report.Unconverted++;
                if(report.Notes.Count<40)report.Notes.Add("Hatch "+label+" retained: "+ex.Message);
            }finally{
                if(strokes!=null)foreach(var stroke in strokes)try{stroke.Dispose();}catch(System.Exception){}
            }
        }
        return report;
    }
}
}
''',encoding="utf-8")
# Run after image isolation and restoration, so raster engine sees identical
# source geometry. Save a dedicated geometry DWG even for hatch-only packs.
p=root/"src/RevitPack.cs";s=p.read_text(encoding="utf-8-sig")
anchor='            // Restore variables in the temporary document before closing it.'
assert s.count(anchor)==1
before=s.rfind('            }',0,s.index(anchor))
assert before>=0
s=s[:before]+'''                stage="Revit hatch fidelity";
                hatchReport=RevitHatchFidelity.Apply(db,modelId);
                if(hatchReport.Converted>0&&geometry.Length==0)geometry=Path.Combine(folder,"geometry.dwg");
'''+s[before:]
s=s.replace('string payloadDiagnosticForReport="No OLE payload required.";','var hatchReport=new RevitHatchReport();string payloadDiagnosticForReport="No OLE payload required.";')
assert s.count('var hatchReport=new RevitHatchReport();')==1
s=s.replace('new XAttribute("olePayloadDiagnostic",payloadDiagnosticForReport),','new XAttribute("olePayloadDiagnostic",payloadDiagnosticForReport),new XAttribute("hatchConverted",hatchReport.Converted),new XAttribute("hatchStrokes",hatchReport.Strokes),new XAttribute("hatchUnconverted",hatchReport.Unconverted),')
assert 'new XAttribute("hatchConverted"' in s
s=s.replace('return "APX OLE diagnostics: "+payloadDiagnosticForReport+',r'return hatchReport.Summary+"\n"+string.Join("\n",hatchReport.Notes)+"\n"+"APX OLE diagnostics: "+payloadDiagnosticForReport+')
assert 'return hatchReport.Summary' in s
p.write_text(s,encoding="utf-8")
edit("src/ReleaseDiagnostics.cs",[
('var shortImages=System.Linq.Enumerable.Select(System.Linq.Enumerable.Take(images,8),l=>l.Split(\';\')[0]);','var hatch=System.Linq.Enumerable.FirstOrDefault(lines,l=>l.StartsWith("Hatch fidelity:",StringComparison.Ordinal));\n            var shortImages=System.Linq.Enumerable.Select(System.Linq.Enumerable.Take(images,8),l=>l.Split(\';\')[0]);'),
('+"\\nFull diagnostics: F2.";','+(hatch==null?"":"\\n"+hatch)+"\\nFull diagnostics: F2.";')
])
# Native verification command uses a synthetic hatch (no private DWG). This
# runs in AutoCAD only, not in the SDK-only CI environment.
(root/"src"/"RevitHatchNativeTest.cs").write_text(r'''using System;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using App=Autodesk.AutoCAD.ApplicationServices.Application;
namespace AP.Str.XClip {
public partial class Entry {
    [CommandMethod("APXHATCHTEST",CommandFlags.Session)]
    public void RevitHatchNativeTest(){
        var doc=App.DocumentManager.MdiActiveDocument;if(doc==null)return;
        var previous=HostApplicationServices.WorkingDatabase;
        try{
            using(var db=new Database(true,true)){
                HostApplicationServices.WorkingDatabase=db;
                var modelId=SymbolUtilityServices.GetBlockModelSpaceId(db);
                using(var tx=db.TransactionManager.StartTransaction()){
                    var model=(BlockTableRecord)tx.GetObject(modelId,OpenMode.ForWrite);
                    var hatch=new Hatch();hatch.SetDatabaseDefaults(db);model.AppendEntity(hatch);tx.AddNewlyCreatedDBObject(hatch,true);
                    hatch.SetHatchPattern(HatchPatternType.PreDefined,"ANSI31");hatch.PatternScale=2;
                    var points=new Point2dCollection(new[]{new Point2d(0,0),new Point2d(300,0),new Point2d(300,200),new Point2d(0,200),new Point2d(0,0)});
                    var bulges=new DoubleCollection(new double[]{0,0,0,0,0});
                    hatch.AppendLoop(HatchLoopTypes.Outermost,points,bulges);hatch.EvaluateHatch(false);tx.Commit();
                }
                var report=RevitHatchFidelity.Apply(db,modelId);
                if(report.Converted!=1||report.Strokes<=0||report.Unconverted!=0)throw new InvalidOperationException(report.Summary+" "+string.Join(" | ",report.Notes));
                using(var tx=db.TransactionManager.StartTransaction()){
                    var model=(BlockTableRecord)tx.GetObject(modelId,OpenMode.ForRead);
                    var entities=model.Cast<ObjectId>().Where(id=>!id.IsErased).Select(id=>tx.GetObject(id,OpenMode.ForRead)).ToArray();
                    if(entities.Length!=report.Strokes||entities.Any(e=>!(e is Line)))throw new InvalidOperationException("Hatch-only geometry mismatch.");
                    tx.Commit();
                }
                doc.Editor.WriteMessage("\nAPXHATCHTEST PASS: "+report.Summary);
            }
        }catch(System.Exception ex){doc.Editor.WriteMessage("\nAPXHATCHTEST FAIL: "+ex);}
        finally{HostApplicationServices.WorkingDatabase=previous;}
    }
}
}
''',encoding="utf-8")
edit("PackageContents.xml",[
('<Command Global="APXNESTEDTEST" Local="APXNESTEDTEST"/>','<Command Global="APXNESTEDTEST" Local="APXNESTEDTEST"/><Command Global="APXHATCHTEST" Local="APXHATCHTEST"/>')
])
for file in ("BUILD_MSI.ps1","src/AP.Str.XClip.csproj","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.15.1" in s;p.write_text(s.replace("1.15.1","1.15.2"),encoding="utf-8")
print("Applied V1.15.2: native pattern stroke fidelity on disposable Revit geometry, bounded conversion and safe fallback.")
