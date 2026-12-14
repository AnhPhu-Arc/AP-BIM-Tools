"""V1.16.2: freeze native TABLE display only in the isolated Revit DWG.
Do not modify the source, the exported main DWG, Excel data links or OLE.
Every table replacement is independently transactional and audited.
"""
from pathlib import Path
import sys
root=Path(sys.argv[1])
def edit(file,pairs):
    p=root/file;s=p.read_text(encoding="utf-8-sig")
    for old,new in pairs:
        assert s.count(old)==1,(file,old[:150],s.count(old))
        s=s.replace(old,new,1)
    p.write_text(s,encoding="utf-8")

(root/"src"/"RevitTableGeometry.cs").write_text(r'''using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using App=Autodesk.AutoCAD.ApplicationServices.Application;
namespace AP.Str.XClip {
internal sealed class RevitTableReport {
    internal int Found,Converted,Retained,Parts,TextParts,ColorRunsRetained;
    internal readonly List<string> Notes=new List<string>();
    internal string Summary=>"Table fidelity: "+Converted+"/"+Found+" converted, "+Retained+" retained, "+Parts+" parts, "+ColorRunsRetained+" mixed-color text runs retained.";
}
internal static class RevitTableGeometry {
    const int MaxTables=5000,MaxParts=100000,MaxCells=50000;
    static string TextKey(IEnumerable<string> values){
        // Compare Unicode character inventory, independent of table traversal
        // and visual wrapping. This is not a substitute for visual QA.
        return new string(string.Concat(values).Normalize(NormalizationForm.FormC).Where(c=>!char.IsWhiteSpace(c)).OrderBy(c=>c).ToArray());
    }
    static string Plain(Entity e){
        if(e is MText mt)return mt.Text;
        if(e is DBText dt)return dt.TextString;
        return "";
    }
    static void Collect(Transaction tr,ObjectId owner,HashSet<ObjectId> seen,List<ObjectId> ids,int depth){
        if(depth>64||seen.Count>20000)throw new InvalidOperationException("Table traversal budget exceeded.");
        if(!seen.Add(owner))return;
        var block=(BlockTableRecord)tr.GetObject(owner,OpenMode.ForRead);
        if(block.IsFromExternalReference||block.IsDependent)return;
        foreach(ObjectId id in block){
            if(id.IsErased)continue;
            var e=tr.GetObject(id,OpenMode.ForRead) as Entity;
            if(e is Table t){
                if(t.Visible)ids.Add(id);
                if(ids.Count>MaxTables)throw new InvalidOperationException("Table count budget exceeded.");
            }else if(e is BlockReference br)Collect(tr,br.BlockTableRecord,seen,ids,depth+1);
        }
    }
    static void Inherit(Entity e,Entity parent){
        // Preserve explicit native cell colors. Resolve ByBlock and layer 0
        // only as the native generated container is removed.
        if(e.LayerId.IsNull||e.Layer=="0")e.LayerId=parent.LayerId;
        if(e.Color.IsByBlock)e.Color=parent.Color;
        if(e.Linetype=="ByBlock")e.LinetypeId=parent.LinetypeId;
        if(e.LineWeight==LineWeight.ByBlock)e.LineWeight=parent.LineWeight;
        e.Visible=e.Visible&&parent.Visible;
    }
    static List<Entity> NativeParts(Entity source){
        var raw=new DBObjectCollection();var parts=new List<Entity>();
        try{
            source.Explode(raw);
            foreach(DBObject item in raw){
                var e=item as Entity;
                if(e==null)throw new InvalidOperationException("Native explode returned non-entity: "+item.GetType().Name);
                Inherit(e,source);parts.Add(e);
            }
            if(parts.Count==0)throw new InvalidOperationException("Native table display produced no entities.");
            return parts;
        }catch{foreach(DBObject item in raw)try{item.Dispose();}catch(System.Exception){}throw;}
    }
    static bool MixedColor(MText mt)=>mt.Contents.IndexOf("\\C",StringComparison.Ordinal)>=0||mt.Contents.IndexOf("\\c",StringComparison.Ordinal)>=0;
    static void Expand(Entity source,List<Entity> leaves,int depth,ref int unresolved){
        if(depth>12||leaves.Count>=MaxParts){source.Dispose();throw new InvalidOperationException("Table component expansion budget exceeded.");}
        if(source is BlockReference br){
            List<Entity> parts=null;
            try{
                if(source is Table||br.IsDynamicBlock||br.AttributeCollection.Count>0)
                    throw new InvalidOperationException("Generated table block contains nested table, dynamic state or attributes.");
                parts=NativeParts(source);
                for(int i=0;i<parts.Count;i++){
                    var child=parts[i];parts[i]=null;Expand(child,leaves,depth+1,ref unresolved);
                }
            }finally{
                if(parts!=null)foreach(var p in parts)if(p!=null)p.Dispose();
                source.Dispose();
            }
            return;
        }
        if(source is MText mt&&MixedColor(mt)){
            List<Entity> parts=null;bool accepted=false;
            try{
                if(!mt.BackgroundFill&&!mt.HasFields){
                    parts=NativeParts(mt);
                    accepted=parts.All(p=>p is DBText)&&TextKey(parts.Select(Plain))==TextKey(new[]{mt.Text})&&leaves.Count+parts.Count<=MaxParts;
                }
            }catch(System.Exception){accepted=false;}
            if(accepted){leaves.AddRange(parts);source.Dispose();return;}
            if(parts!=null)foreach(var p in parts)p.Dispose();
            unresolved++;
        }
        // No proxy, new table or OLE may silently pass this replacement.
        if(!(source is Curve)&&!(source is DBText)&&!(source is MText)&&!(source is Hatch)&&!(source is Solid)&&!(source is DBPoint)){
            string kind=source.GetType().Name;source.Dispose();throw new InvalidOperationException("Unsupported generated table component: "+kind);
        }
        leaves.Add(source);
    }
    internal static RevitTableReport Apply(Database db,ObjectId modelId){
        var report=new RevitTableReport();var ids=new List<ObjectId>();
        using(var tr=db.TransactionManager.StartTransaction()){
            Collect(tr,modelId,new HashSet<ObjectId>(),ids,0);tr.Commit();
        }
        report.Found=ids.Count;
        foreach(var id in ids){
            var leaves=new List<Entity>();List<Entity> roots=null;int unresolved=0;
            try{
                using(var tr=db.TransactionManager.StartTransaction()){
                    var table=(Table)tr.GetObject(id,OpenMode.ForRead);
                    int rows=table.Rows.Count,cols=table.Columns.Count;
                    if(rows<=0||cols<=0||(long)rows*cols>MaxCells)throw new InvalidOperationException("Table cell budget.");
                    var expected=new List<string>();
                    for(int r=0;r<rows;r++)for(int c=0;c<cols;c++){
                        string cell=table.Cells[r,c].GetTextString(FormatOption.IgnoreMtextFormat);
                        if(!string.IsNullOrWhiteSpace(cell))expected.Add(cell);
                    }
                    var bounds=table.GeometricExtents;
                    roots=NativeParts(table);
                    for(int i=0;i<roots.Count;i++){
                        var child=roots[i];roots[i]=null;Expand(child,leaves,0,ref unresolved);
                    }
                    if(leaves.Count==0||report.Parts+leaves.Count>MaxParts)throw new InvalidOperationException("Table total component budget.");
                    if(TextKey(expected)!=TextKey(leaves.Select(Plain)))throw new InvalidOperationException("Native table text inventory changed; original retained.");
                    var owner=(BlockTableRecord)tr.GetObject(table.OwnerId,OpenMode.ForWrite);
                    var order=(DrawOrderTable)tr.GetObject(owner.DrawOrderTableId,OpenMode.ForWrite);
                    var added=new ObjectIdCollection();Extents3d? actual=null;
                    int textParts=0,fillParts=0;
                    foreach(var part in leaves){
                        if(part is DBText||part is MText)textParts++;
                        if(part is Solid||part is Hatch)fillParts++;
                        owner.AppendEntity(part);tr.AddNewlyCreatedDBObject(part,true);added.Add(part.ObjectId);
                        var ext=part.GeometricExtents;
                        if(actual.HasValue){var a=actual.Value;a.AddExtents(ext);actual=a;}else actual=ext;
                    }
                    if(!actual.HasValue)throw new InvalidOperationException("Missing table display extents.");
                    double tol=Math.Max(1e-5,bounds.MinPoint.DistanceTo(bounds.MaxPoint)*.005);
                    if(bounds.MinPoint.DistanceTo(actual.Value.MinPoint)>tol||bounds.MaxPoint.DistanceTo(actual.Value.MaxPoint)>tol)
                        throw new InvalidOperationException("Native table display bounds changed; original retained.");
                    order.MoveBelow(added,id);
                    var writable=(Table)tr.GetObject(id,OpenMode.ForWrite,false,true);
                    writable.Erase();tr.Commit();
                    report.Converted++;report.Parts+=added.Count;report.TextParts+=textParts;report.ColorRunsRetained+=unresolved;
                    report.Notes.Add("TABLE "+id.Handle+": "+rows+"x"+cols+"; nonempty cells="+expected.Count+"; parts="+added.Count+"; text="+textParts+"; fills="+fillParts+"; mixed-color runs retained="+unresolved+"; text inventory and bounds checked.");
                }
            }catch(System.Exception ex){
                report.Retained++;report.Notes.Add("TABLE "+id.Handle+" retained: "+ex.Message);
            }finally{
                if(roots!=null)foreach(var p in roots)if(p!=null)try{p.Dispose();}catch(System.Exception){}
                foreach(var p in leaves)try{p.Dispose();}catch(System.Exception){}
            }
        }
        return report;
    }
}
public partial class Entry {
    [CommandMethod("APXTABLETEST",CommandFlags.Session)]
    public void TableNativeTest(){
        var doc=App.DocumentManager.MdiActiveDocument;if(doc==null)return;
        var prev=HostApplicationServices.WorkingDatabase;
        try{
            using(var db=new Database(true,true)){
                HostApplicationServices.WorkingDatabase=db;
                var modelId=SymbolUtilityServices.GetBlockModelSpaceId(db);
                using(var tr=db.TransactionManager.StartTransaction()){
                    var model=(BlockTableRecord)tr.GetObject(modelId,OpenMode.ForWrite);
                    var t=new Table();t.SetDatabaseDefaults(db);t.TableStyle=db.Tablestyle;
                    t.SetSize(3,2);t.SetRowHeight(12);t.SetColumnWidth(120);t.Position=Point3d.Origin;
                    model.AppendEntity(t);tr.AddNewlyCreatedDBObject(t,true);
                    t.Cells[0,0].TextString="FINISH LEGEND";t.Cells[1,0].TextString="GỖ PLYWOOD";t.Cells[1,1].TextString="PLYWOOD";
                    t.Cells[2,0].TextString="LÒ XO THÉP";t.Cells[2,1].TextString="STEEL SPRING";
                    t.Cells[1,0].ContentColor=Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,7);
                    t.Cells[1,1].ContentColor=Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,3);
                    t.GenerateLayout();tr.Commit();
                }
                var r=RevitTableGeometry.Apply(db,modelId);
                if(r.Found!=1||r.Converted!=1||r.Retained!=0||r.TextParts<2)throw new InvalidOperationException(r.Summary+" "+string.Join(" | ",r.Notes));
                using(var tr=db.TransactionManager.StartTransaction()){
                    var model=(BlockTableRecord)tr.GetObject(modelId,OpenMode.ForRead);
                    var entities=model.Cast<ObjectId>().Where(id=>!id.IsErased).Select(id=>tr.GetObject(id,OpenMode.ForRead) as Entity).ToArray();
                    if(entities.Any(e=>e is Table)||!entities.Any(e=>(e is DBText||e is MText)&&e.ColorIndex==3))
                        throw new InvalidOperationException("Native table/color regression.");
                    tr.Commit();
                }
                doc.Editor.WriteMessage("\nAPXTABLETEST PASS: "+r.Summary);
            }
        }catch(System.Exception ex){doc.Editor.WriteMessage("\nAPXTABLETEST FAIL: "+ex);}
        finally{HostApplicationServices.WorkingDatabase=prev;}
    }
}
}
''',encoding="utf-8")

edit("src/RevitPack.cs",[
('var hatchReport=new RevitHatchReport();',
 'var hatchReport=new RevitHatchReport();var tableReport=new RevitTableReport();'),
('                stage="Revit hatch fidelity";',
 '''                stage="Revit table fidelity";
                tableReport=RevitTableGeometry.Apply(db,modelId);
                if(tableReport.Converted>0&&geometry.Length==0)geometry=Path.Combine(folder,"geometry.dwg");
                stage="Revit hatch fidelity";'''),
('new XAttribute("hatchEngine","1.16.1"),',
 'new XAttribute("hatchEngine","1.16.2"),new XAttribute("tableEngine","1.16.2"),new XAttribute("tableFound",tableReport.Found),new XAttribute("tableConverted",tableReport.Converted),new XAttribute("tableRetained",tableReport.Retained),new XAttribute("tableParts",tableReport.Parts),new XAttribute("tableTextParts",tableReport.TextParts),new XAttribute("tableColorRunsRetained",tableReport.ColorRunsRetained),'),
('new XElement("hatchDiagnostics",hatchReport.Notes.Select(note=>new XElement("note",note))),',
 'new XElement("tableDiagnostics",tableReport.Notes.Select(note=>new XElement("note",note))),new XElement("hatchDiagnostics",hatchReport.Notes.Select(note=>new XElement("note",note))),')
])
edit("revit/SmartImport.cs",[
('var hatchEngine=(string)root.Attribute("hatchEngine");',
 '''var tableEngine=(string)root.Attribute("tableEngine");
        string tableStatus="";
        if(tableEngine!=null){
            int found=(int?)root.Attribute("tableFound")??0,convertedTables=(int?)root.Attribute("tableConverted")??0,retainedTables=(int?)root.Attribute("tableRetained")??0,parts=(int?)root.Attribute("tableParts")??0,runs=(int?)root.Attribute("tableColorRunsRetained")??0;
            tableStatus="\\nTable fidelity: "+convertedTables+"/"+found+" converted, "+retainedTables+" retained, "+parts+" parts, "+runs+" mixed-color runs retained.";
            if(retainedTables>0||runs>0)tableStatus+=" WARNING: table appearance not fully verified.";
        }
        var hatchEngine=(string)root.Attribute("hatchEngine");'''),
('string geom=Attr(root,"geometry");',
 'p.HatchStatus+=tableStatus;\n        string geom=Attr(root,"geometry");')
])
edit("PackageContents.xml",[
('<Command Global="APXHATCHAUDIT" Local="APXHATCHAUDIT"/>',
 '<Command Global="APXHATCHAUDIT" Local="APXHATCHAUDIT"/><Command Global="APXTABLETEST" Local="APXTABLETEST"/>')
])
for file in ("BUILD_MSI.ps1","src/AP.Str.XClip.csproj","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.16.1" in s;p.write_text(s.replace("1.16.1","1.16.2"),encoding="utf-8")
print("Applied V1.16.2: transactional native table display freeze; Unicode inventory/bounds check; preserve original Excel and OLE.")
