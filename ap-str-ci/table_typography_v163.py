"""V1.16.3: table-only typography freeze + explicit appearance snapshot mode.
Vector remains default. Visual mode uses the existing calibrated image pipeline
only for native TABLE instances, without changing source DWG or Excel links.
"""
from pathlib import Path
import sys
root=Path(sys.argv[1])
def edit(file,pairs):
    p=root/file;s=p.read_text(encoding="utf-8-sig")
    for old,new in pairs:
        assert s.count(old)==1,(file,old[:160],s.count(old))
        s=s.replace(old,new,1)
    p.write_text(s,encoding="utf-8")

(root/"src"/"TableAppearanceMode.cs").write_text(r'''using System;
using System.IO;
using Autodesk.AutoCAD.Runtime;
using App=Autodesk.AutoCAD.ApplicationServices.Application;
namespace AP.Str.XClip {
internal static class TableAppearanceMode {
    static string Pref=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AP-STR","table-appearance-mode.txt");
    internal static bool Visual {
        get {try{return File.Exists(Pref)&&File.ReadAllText(Pref).Trim()=="visual";}catch(System.Exception){return false;}}
    }
    internal static void Set(bool visual){
        Directory.CreateDirectory(Path.GetDirectoryName(Pref));
        File.WriteAllText(Pref,visual?"visual":"vector");
    }
}
public partial class Entry {
    [CommandMethod("APXTABLEVISUAL")]
    public void TableVisualMode(){SetTableAppearance(true);}
    [CommandMethod("APXTABLEVECTOR")]
    public void TableVectorMode(){SetTableAppearance(false);}
    static void SetTableAppearance(bool visual){
        var doc=App.DocumentManager.MdiActiveDocument;
        if(doc==null)return;
        try{
            TableAppearanceMode.Set(visual);
            doc.Editor.WriteMessage(visual?
                "\nAP-STR TABLE: VISUAL (native AutoCAD plotted images for eligible tables in NEW Revit packs; opaque plot background; table text not editable in Revit).":
                "\nAP-STR TABLE: VECTOR (native table text and grid geometry in NEW Revit packs).");
        }catch(System.Exception ex){doc.Editor.WriteMessage("\nTable mode not saved: "+ex.Message);}
    }
}
}
''',encoding="utf-8")

edit("src/RevitTableGeometry.cs",[
('    internal int Found,Converted,Retained,Parts,TextParts,ColorRunsRetained;',
 '    internal int Found,Converted,Retained,Parts,TextParts,ColorRunsRetained,TextRunsFrozen,ExplicitColors,ShxTextParts;'),
('    static bool MixedColor(MText mt)=>mt.Contents.IndexOf("\\\\C",StringComparison.Ordinal)>=0||mt.Contents.IndexOf("\\\\c",StringComparison.Ordinal)>=0;',
 r'''    static string OrderedText(IEnumerable<string> values)=>new string(string.Concat(values).Normalize(NormalizationForm.FormC).Where(c=>!char.IsWhiteSpace(c)).ToArray());
    static bool VerifyTextGeometry(MText original,List<Entity> parts){
        if(parts.Count==0||!parts.All(p=>p is DBText))return false;
        if(OrderedText(parts.Select(Plain))!=OrderedText(new[]{original.Text}))return false;
        // Native text runs must remain in the original cell footprint.
        // Refuse a replacement that changes wrapping, placement or width.
        try{
            var expected=original.GeometricExtents;
            var actual=parts[0].GeometricExtents;
            foreach(var part in parts.Skip(1))actual.AddExtents(part.GeometricExtents);
            double tol=Math.Max(1e-6,original.TextHeight*.15);
            return expected.MinPoint.DistanceTo(actual.MinPoint)<=tol&&expected.MaxPoint.DistanceTo(actual.MaxPoint)<=tol;
        }catch(System.Exception){return false;}
    }
    static bool FreezeTextColor(Entity e,Transaction tr){
        if(!(e is DBText)&&!(e is MText))return false;
        // Preserve ACI 7 (adaptive white/black), ByBlock and layer-0
        // inheritance. Resolve ordinary explicit/by-layer colors to RGB.
        var color=e.Color;
        if(color.IsByBlock)return false;
        if(color.IsByLayer){
            if(e.LayerId.IsNull||e.Layer=="0")return false;
            color=((LayerTableRecord)tr.GetObject(e.LayerId,OpenMode.ForRead)).Color;
        }
        if(color.IsByAci&&color.ColorIndex==7){e.Color=color;return true;}
        if(color.IsByAci||color.IsByColor){
            var rgb=color.ColorValue;
            e.Color=Autodesk.AutoCAD.Colors.Color.FromRgb(rgb.R,rgb.G,rgb.B);return true;
        }
        return false;
    }
    static string FontInfo(Entity e,Transaction tr,out bool shx){
        shx=false;
        ObjectId style=e is DBText dt?dt.TextStyleId:((MText)e).TextStyleId;
        var record=(TextStyleTableRecord)tr.GetObject(style,OpenMode.ForRead);
        string file=record.FileName??"";
        shx=file.EndsWith(".shx",StringComparison.OrdinalIgnoreCase);
        return record.Name+" font="+file+" styleWidth="+record.XScale.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+
            (e is DBText d?" width="+d.WidthFactor.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+" height="+d.Height.ToString("R",System.Globalization.CultureInfo.InvariantCulture):" MTEXT height="+((MText)e).TextHeight.ToString("R",System.Globalization.CultureInfo.InvariantCulture))+
            " color="+e.Color;
    }'''),
('if(source is MText mt&&MixedColor(mt)){','if(source is MText mt){'),
('accepted=parts.All(p=>p is DBText)&&TextKey(parts.Select(Plain))==TextKey(new[]{mt.Text})&&leaves.Count+parts.Count<=MaxParts;',
 'accepted=VerifyTextGeometry(mt,parts)&&leaves.Count+parts.Count<=MaxParts;'),
('int textParts=0,fillParts=0;', 'int textParts=0,fillParts=0,explicitColors=0,shxParts=0,frozenRuns=0;var fonts=new HashSet<string>();'),
('if(part is DBText||part is MText)textParts++;',
 '''if(part is DBText||part is MText){
                            textParts++;
                            if(FreezeTextColor(part,tr))explicitColors++;
                            if(part is DBText)frozenRuns++;
                            fonts.Add(FontInfo(part,tr,out bool shx));
                            if(shx)shxParts++;
                        }'''),
('report.ColorRunsRetained+=unresolved;',
 'report.ColorRunsRetained+=unresolved;report.TextRunsFrozen+=frozenRuns;report.ExplicitColors+=explicitColors;report.ShxTextParts+=shxParts;'),
('"; text inventory and bounds checked.");',
 '"; text inventory and bounds checked.");\n                    report.Notes.Add("TABLE "+id.Handle+" typography: "+frozenRuns+" DBText runs; "+unresolved+" MTEXT runs retained; "+explicitColors+" explicit colors; "+shxParts+" SHX parts; "+string.Join(" | ",fonts.Take(30)));'),
(' mixed-color text runs retained.', ' MTEXT runs retained.')
])
# Explicit visual mode uses the existing calibrated OLE/image placement path,
# but never changes the normal graphic inventory contract or original file.
edit("src/NestedRevitGraphics.cs",[
('var contains=new Dictionary<ObjectId,bool>();',
 '''var contains=new Dictionary<ObjectId,bool>();
        bool tableVisual=TableAppearanceMode.Visual;
        var tableContains=new Dictionary<ObjectId,bool>();
        bool HasTable(ObjectId owner,HashSet<ObjectId> active,int depth){
            if(!tableVisual)return false;
            if(depth>64||!active.Add(owner))throw new InvalidOperationException("Table visual traversal nesting limit.");
            try{
                if(tableContains.TryGetValue(owner,out bool cached))return cached;
                var rec=(BlockTableRecord)tr.GetObject(owner,OpenMode.ForRead);
                if(rec.IsFromExternalReference||rec.IsDependent)return false;
                bool found=false;
                foreach(ObjectId id in rec){
                    if(id.IsErased)continue;
                    var e=tr.GetObject(id,OpenMode.ForRead);
                    if(e is Table){found=true;break;}
                    if(e is BlockReference br&&HasTable(br.BlockTableRecord,active,depth+1)){found=true;break;}
                }
                tableContains[owner]=found;return found;
            }finally{active.Remove(owner);}
        }'''),
('found=GraphicAssets.Scan(db,tr,new[]{b.ObjectId}).Counts.Count>0;contains.Add(key,found);',
 'found=GraphicAssets.Scan(db,tr,new[]{b.ObjectId}).Counts.Count>0||HasTable(key,new HashSet<ObjectId>(),0);contains.Add(key,found);'),
('if(e is BlockReference b){',
 'if(e is BlockReference b&&!(tableVisual&&e is Table)){'),
('}else if(GraphicAssets.IsGraphic(e)){\n                            occurrences++;',
 '''}else if(GraphicAssets.IsGraphic(e)||(tableVisual&&e is Table)){
                            bool isTable=tableVisual&&e is Table;
                            if(!isTable)occurrences++;'''),
('var local=GraphicAssets.Bounds(e,db);',
 '''if(isTable){
                                var table=(Table)e;
                                var normal=table.Normal;
                                if(Math.Abs(normal.X)>1e-8||Math.Abs(normal.Y)>1e-8||normal.Z<.99999999||
                                   Math.Abs(Math.Sin(2*table.Rotation))>1e-8)
                                    throw new InvalidOperationException("Table visual mode needs axis-aligned planar TABLE; use APXTABLEVECTOR for "+route);
                            }
                            var local=isTable?e.GeometricExtents:GraphicAssets.Bounds(e,db);'''),
('Layer=layer,NativePath=depth==0||axes==1?OriginalRasterPath(tr,e,dir):null,',
 'Layer=layer,NativePath=!isTable&&(depth==0||axes==1)?OriginalRasterPath(tr,e,dir):null,'),
('Nested=depth>0,AllowOriginal=depth==0||axes==1',
 'Nested=depth>0,AllowOriginal=!isTable&&(depth==0||axes==1)')
])
edit("src/RevitPack.cs",[
('if(quality=="plot-high-graphics"&&graphic.Kind=="Ole2Frame"){',
 'if(quality=="plot-high-graphics"&&(graphic.Kind=="Ole2Frame"||graphic.Kind=="Table")){'),
('new XAttribute("hatchEngine","1.16.2"),new XAttribute("tableEngine","1.16.2"),',
 '''new XAttribute("hatchEngine","1.16.2"),new XAttribute("tableEngine","1.16.3"),new XAttribute("tableAppearanceMode",TableAppearanceMode.Visual?"visual":"vector"),new XAttribute("tableVisualCount",rows.Count(r=>(string)r.Attribute("kind")=="Table")),new XAttribute("tableTextRunsFrozen",tableReport.TextRunsFrozen),new XAttribute("tableExplicitColors",tableReport.ExplicitColors),new XAttribute("tableShxParts",tableReport.ShxTextParts),''')
])
edit("revit/SmartImport.cs",[
('tableStatus="\\nTable fidelity: "+convertedTables+"/"+found+" converted, "+retainedTables+" retained, "+parts+" parts, "+runs+" mixed-color runs retained.";',
 '''int visual=(int?)root.Attribute("tableVisualCount")??0,shx=(int?)root.Attribute("tableShxParts")??0,frozen=(int?)root.Attribute("tableTextRunsFrozen")??0,colors=(int?)root.Attribute("tableExplicitColors")??0;
            tableStatus="\\nTable fidelity: "+convertedTables+"/"+found+" vector converted, "+retainedTables+" retained, "+parts+" parts, "+runs+" MTEXT runs retained; "+frozen+" frozen text runs, "+colors+" explicit colors, "+shx+" SHX parts; visual tables="+visual+".";
            if(shx>0)tableStatus+=" SHX fonts may be mapped by Revit; use APXTABLEVISUAL in AutoCAD if appearance differs.";
            if(visual>0)tableStatus+=" Visual tables are embedded plotted images, not editable Revit text; verify plot colors and background.";''')
])
edit("PackageContents.xml",[
('<Command Global="APXTABLETEST" Local="APXTABLETEST"/>',
 '<Command Global="APXTABLETEST" Local="APXTABLETEST"/><Command Global="APXTABLEVISUAL" Local="APXTABLEVISUAL"/><Command Global="APXTABLEVECTOR" Local="APXTABLEVECTOR"/>')
])
for file in ("BUILD_MSI.ps1","src/AP.Str.XClip.csproj","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.16.2" in s;p.write_text(s.replace("1.16.2","1.16.3"),encoding="utf-8")
print("Applied V1.16.3: verify native table text run position and explicit colors; opt-in table-only native plotted appearance.")
