"""V1.15.9 isolated hatch display layers, scoped Revit pen override and block overlap audit.
The main exported DWG and original geometry remain unchanged. Only the
disposable Revit geometry gets display layers. No destructive deduplication.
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

(root/"src"/"HatchDisplayLayers.cs").write_text(r'''using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
namespace AP.Str.XClip {
internal static class HatchDisplayLayers {
    // Keep layer 0 on block entities: it inherits INSERT visibility and color.
    // New layers exist exclusively in the temporary Revit geometry database.
    internal static string Name(string source,string kind){
        using(var sha=System.Security.Cryptography.SHA256.Create()){
            string digest=BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(source.ToUpperInvariant()))).Replace("-","").Substring(0,16);
            var readable=new string(source.Where(c=>char.IsLetterOrDigit(c)||c=='_'||c=='-').Take(40).ToArray());
            return "APX_H"+kind+"_"+readable+"_"+digest;
        }
    }
    internal static ObjectId Get(Database db,Transaction tx,ObjectId sourceId,string kind,Dictionary<string,string> pending){
        var source=(LayerTableRecord)tx.GetObject(sourceId,OpenMode.ForRead);
        if(source.Name=="0"||source.IsDependent)return sourceId;
        string name=Name(source.Name,kind);
        var table=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead);
        ObjectId result;
        if(table.Has(name))result=table[name];
        else{
            if(!table.IsWriteEnabled)table.UpgradeOpen();
            var layer=new LayerTableRecord{
                Name=name,Color=source.Color,LinetypeObjectId=source.LinetypeObjectId,
                LineWeight=kind=="V"?LineWeight.LineWeight000:source.LineWeight,
                IsOff=source.IsOff,IsFrozen=source.IsFrozen,IsPlottable=source.IsPlottable,
                Transparency=source.Transparency
            };
            result=table.Add(layer);tx.AddNewlyCreatedDBObject(layer,true);
        }
        pending[name]=source.Name;return result;
    }
}
}
''',encoding="utf-8")
edit("src/RevitHatchFidelity.cs",[
('internal readonly List<string> Notes=new List<string>();',
 'internal readonly List<string> Notes=new List<string>();\n    internal readonly Dictionary<string,string> DisplayLayers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);'),
('List<Entity> strokes=null;var glyphs=new List<Entity>();',
 'List<Entity> strokes=null;var glyphs=new List<Entity>();var displayLayers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);'),
('''                        report.Preserved++;tr.Commit();continue;''',
'''                        // Separate true fills from pattern linework. Do not erase,
                        // recolor, move in draw order, or alter the fill boundaries.
                        h.LayerId=HatchDisplayLayers.Get(db,tr,h.LayerId,"F",displayLayers);
                        tr.Commit();
                        foreach(var pair in displayLayers)report.DisplayLayers[pair.Key]=pair.Value;
                        report.Preserved++;continue;'''),
('var appended=new ObjectIdCollection();\n                    double minDotMm=',
 'var appended=new ObjectIdCollection();\n                    ObjectId vectorLayer=ObjectId.Null,dotLayer=ObjectId.Null;\n                    double minDotMm='),
('output.Visible=h.Visible;output.LinetypeId=db.ContinuousLinetype;',
 '''output.Visible=h.Visible;output.LinetypeId=db.ContinuousLinetype;
                        if(output is Line){
                            if(vectorLayer.IsNull)vectorLayer=HatchDisplayLayers.Get(db,tr,h.LayerId,"V",displayLayers);
                            output.LayerId=vectorLayer;
                        }else{
                            if(dotLayer.IsNull)dotLayer=HatchDisplayLayers.Get(db,tr,h.LayerId,"D",displayLayers);
                            output.LayerId=dotLayer;
                        }
                        if(output is Line&&output.LayerId!=h.LayerId)output.LineWeight=LineWeight.LineWeight000;'''),
('report.Converted++;if(pass==1)report.StoredRecovered++;',
 'foreach(var pair in displayLayers)report.DisplayLayers[pair.Key]=pair.Value;\n                    report.Converted++;if(pass==1)report.StoredRecovered++;')
])
edit("src/RevitPack.cs",[
('new XAttribute("hatchEngine","1.15.8")','new XAttribute("hatchEngine","1.15.9")'),
('if((hatchReport.Converted>0||hatchReport.ExistingPoints>0)&&geometry.Length==0)',
 'if((hatchReport.Converted>0||hatchReport.ExistingPoints>0||hatchReport.DisplayLayers.Count>0)&&geometry.Length==0)'),
('new XElement("hatchDiagnostics",hatchReport.Notes.Select(note=>new XElement("note",note))),rows)',
 'new XElement("hatchDiagnostics",hatchReport.Notes.Select(note=>new XElement("note",note))),new XElement("hatchDisplayLayers",hatchReport.DisplayLayers.OrderBy(pair=>pair.Key).Select(pair=>new XElement("layer",new XAttribute("name",pair.Key),new XAttribute("source",pair.Value)))),rows)')
])
# Keep the user's original layer filter semantics; add generated layers
# only when their originating source layer is selected.
edit("revit/SmartImport.cs",[
('internal string Geometry,GeometryHash,Layer,Units,HatchStatus;',
 'internal string Geometry,GeometryHash,Layer,Units,HatchStatus;internal Dictionary<string,string> HatchLayers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);'),
('var hatchEngine=(string)root.Attribute("hatchEngine");',
 '''var hatchLayerRoot=root.Element("hatchDisplayLayers");
        if(hatchLayerRoot!=null)foreach(var row in hatchLayerRoot.Elements("layer")){
            string name=Attr(row,"name"),source=Attr(row,"source");
            if(!name.StartsWith("APX_H",StringComparison.OrdinalIgnoreCase)||string.IsNullOrWhiteSpace(source)||p.HatchLayers.ContainsKey(name))
                throw new InvalidDataException("Invalid hatch display layer mapping.");
            p.HatchLayers.Add(name,source);
        }
        var hatchEngine=(string)root.Attribute("hatchEngine");'''),
('var layers=new List<string>(settings.Layers);if(p.Images.Count>0)layers.Add(p.Layer);',
 '''var layers=new List<string>(settings.Layers);
                            foreach(var pair in p.HatchLayers)if(settings.Layers.Contains(pair.Value,StringComparer.OrdinalIgnoreCase))layers.Add(pair.Key);
                            if(p.Images.Count>0)layers.Add(p.Layer);'''),
('doc.Regenerate();var imported=doc.GetElement(id) as ImportInstance;if(imported==null)throw new InvalidOperationException("CAD import instance not created.");',
 '''doc.Regenerate();var imported=doc.GetElement(id) as ImportInstance;if(imported==null)throw new InvalidOperationException("CAD import instance not created.");
                    ApplyHatchDisplay(view,imported,p,failures.Warnings);'''),
('    static string SnapshotGeometry(Pack p) {',
 '''    static void ApplyHatchDisplay(View view,ImportInstance imported,Pack p,ICollection<string> warnings){
        if(p.HatchLayers.Count==0)return;
        int applied=0;
        var category=imported.Category;
        if(category!=null)foreach(Category layer in category.SubCategories){
            if(!layer.Name.StartsWith("APX_HV_",StringComparison.OrdinalIgnoreCase)||!p.HatchLayers.ContainsKey(layer.Name))continue;
            try{
                var og=view.GetCategoryOverrides(layer.Id);
                og.SetProjectionLineWeight(1);
                view.SetCategoryOverrides(layer.Id,og);
                if(view.GetCategoryOverrides(layer.Id).ProjectionLineWeight!=1)
                    throw new InvalidOperationException("Line weight override did not persist.");
                applied++;
            }catch(System.Exception ex){warnings.Add("Hatch layer "+layer.Name+" could not apply scoped thin pen: "+ex.Message);}
        }
        if(applied==0&&p.HatchLayers.Keys.Any(k=>k.StartsWith("APX_HV_",StringComparison.OrdinalIgnoreCase)))
            warnings.Add("No generated pattern layer received a thin-pen override. Check Imported Categories in target view.");
        warnings.Add("Hatch display: "+applied+" pattern layer(s) set to projection weight 1; APX_HF layers are original fills, APX_HD are dot glyphs.");
    }
    static string SnapshotGeometry(Pack p) {''')
])
# Add evidence about overlapping INSERTs without guessing that two
# different definitions at one insertion point are erroneous duplicates.
edit("src/HatchAuditCommand.cs",[
('int hatch=0,solid=0,points=0,lines=0;',
 '''int hatch=0,solid=0,points=0,lines=0;
        var insertionGroups=new Dictionary<string,List<string>>();
        var positionGroups=new Dictionary<string,List<string>>();
        foreach(var id in ordered){
            if(!(tx.GetObject(id,OpenMode.ForRead) is BlockReference br))continue;
            string transform=string.Join(",",br.BlockTransform.ToArray().Select(v=>v.ToString("R",CultureInfo.InvariantCulture)));
            string key=br.BlockTableRecord.Handle+"|"+transform+"|"+br.Layer+"|"+br.Visible;
            if(!insertionGroups.TryGetValue(key,out var same)){same=new List<string>();insertionGroups.Add(key,same);}
            same.Add(br.Handle.ToString());
            var p=br.Position;
            string pos=string.Join(",",new[]{p.X,p.Y,p.Z}.Select(v=>v.ToString("R",CultureInfo.InvariantCulture)));
            if(!positionGroups.TryGetValue(pos,out var stack)){stack=new List<string>();positionGroups.Add(pos,stack);}
            stack.Add(br.Handle+"("+br.BlockTableRecord.Handle+")");
        }
        foreach(var group in insertionGroups.Where(g=>g.Value.Count>1))rows.Add("COINCIDENT_INSERT_CANDIDATE | owner="+b.Name+" | handles="+string.Join(",",group.Value)+" | identical definition/transform/layer/visibility; attribute and clip state not compared");
        foreach(var group in positionGroups.Where(g=>g.Value.Count>1))rows.Add("SHARED_INSERT_POSITION | owner="+b.Name+" | point="+group.Key+" | handles(definitions)="+string.Join(",",group.Value)+" | not proof of duplicate geometry");''')
])
for file in ("BUILD_MSI.ps1","src/AP.Str.XClip.csproj","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.15.8" in s;p.write_text(s.replace("1.15.8","1.15.9"),encoding="utf-8")
print("Applied V1.15.9: split pattern/fill/dot display layers on isolated geometry; preserve filter mapping; scoped Revit pen override; overlap audit.")
