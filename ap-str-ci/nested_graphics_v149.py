from pathlib import Path
import sys
root=Path(sys.argv[1])
def edit(file,pairs):
    p=root/file;s=p.read_text(encoding="utf-8-sig")
    for old,new in pairs:
        assert s.count(old)==1,(file,old[:160],s.count(old))
        s=s.replace(old,new,1)
    p.write_text(s,encoding="utf-8")
def write(file,s):
    (root/file).write_text(s,encoding="utf-8")

write("src/NestedGraphicPolicy.cs",r'''using System;
using System.Collections.Generic;
using System.Linq;
namespace AP.Str.XClip {
internal static class NestedGraphicPolicy {
    // Classify transformed local unit axes. 1 = axis preserving positive,
    // 2 = rectangular but rotated/mirrored; 0 = tilted or skewed.
    internal static int Axes(double ux,double uy,double uz,double vx,double vy,double vz){
        double u=Math.Sqrt(ux*ux+uy*uy+uz*uz),v=Math.Sqrt(vx*vx+vy*vy+vz*vz);
        if(double.IsNaN(u)||double.IsNaN(v)||double.IsInfinity(u)||double.IsInfinity(v)||u<1e-12||v<1e-12)return 0;
        double eps=1e-8;
        if(Math.Abs(uz)>u*eps||Math.Abs(vz)>v*eps)return 0;
        if(Math.Abs(uy)<=u*eps&&Math.Abs(vx)<=v*eps)return ux>0&&vy>0?1:2;
        if(Math.Abs(ux)<=u*eps&&Math.Abs(vy)<=v*eps)return 2;
        return 0;
    }
    internal static bool Keep<T>(ISet<T> path,T entity,bool originallyVisible)=>originallyVisible&&path.Contains(entity);
    internal static bool LayerSelected(IEnumerable<string> required,ISet<string> selected)=>required.All(selected.Contains);
}
}
''')
write("src/NestedRevitGraphics.cs",r'''using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.DatabaseServices.Filters;
using Autodesk.AutoCAD.Geometry;
namespace AP.Str.XClip {
public partial class Entry {
    // Scan actual INSERT paths, not just definitions. A shared definition can
    // appear in several differently placed references. Never explode a block
    // or clone its entire contents merely to obtain an image.
    static int CollectRevitGraphics(Database db,Transaction tr,ObjectId modelId,string dir,
        Dictionary<ObjectId,bool> all,List<GraphicItem> graphics,List<ObjectId> remove){
        var seenLeaves=new HashSet<ObjectId>();
        var stack=new HashSet<ObjectId>();
        var path=new List<ObjectId>();
        var required=new List<string>();
        var contains=new Dictionary<ObjectId,bool>();
        int occurrences=0,visits=0;
        bool HasGraphics(BlockReference b){
            var key=b.BlockTableRecord;
            if(!contains.TryGetValue(key,out bool found)){
                found=GraphicAssets.Scan(db,tr,new[]{b.ObjectId}).Counts.Count>0;contains.Add(key,found);
            }
            return found;
        }
        bool ActiveClip(BlockReference b){
            if(b.ExtensionDictionary.IsNull)return false;
            var d=(DBDictionary)tr.GetObject(b.ExtensionDictionary,OpenMode.ForRead);
            if(!d.Contains("ACAD_FILTER"))return false;
            var filters=(DBDictionary)tr.GetObject(d.GetAt("ACAD_FILTER"),OpenMode.ForRead);
            return filters.Contains("SPATIAL")&&tr.GetObject(filters.GetAt("SPATIAL"),OpenMode.ForRead) is SpatialFilter sf&&sf.Definition.Enabled;
        }
        void Record(Entity e){if(!all.ContainsKey(e.ObjectId))all.Add(e.ObjectId,e.Visible);}
        void Visit(ObjectId owner,Matrix3d toWorld,bool parentVisible,string inherited,bool clipped,bool array,int depth){
            if(depth>64||!stack.Add(owner))throw new InvalidOperationException("Nested graphic audit: cyclic or excessive block nesting.");
            try{
                var rec=(BlockTableRecord)tr.GetObject(owner,OpenMode.ForRead);
                if(rec.IsFromExternalReference)return;
                foreach(ObjectId id in rec){
                    if(id.IsErased)continue;
                    var e=tr.GetObject(id,OpenMode.ForRead) as Entity;if(e==null)continue;
                    if(++visits>2000000)throw new InvalidOperationException("Nested graphic traversal budget exceeded.");
                    Record(e);
                    // Layer 0 of an INSERT inherits the insertion layer.
                    string layer=depth>0&&e.Layer=="0"?inherited:e.Layer;
                    bool visible=parentVisible&&GraphicVisible(tr,e);
                    path.Add(id);
                    required.Add(layer);
                    try{
                        if(e is BlockReference b){
                            foreach(ObjectId aid in b.AttributeCollection){
                                if(!aid.IsErased&&tr.GetObject(aid,OpenMode.ForRead) is Entity attr)Record(attr);
                            }
                            if(!HasGraphics(b))continue;
                            // Composition is parent * child; verify on native points in self-test.
                            Visit(b.BlockTableRecord,toWorld*b.BlockTransform,visible,layer,
                                clipped||ActiveClip(b),array||b is MInsertBlock,depth+1);
                        }else if(GraphicAssets.IsGraphic(e)){
                            occurrences++;
                            if(seenLeaves.Add(id))remove.Add(id);
                            if(!visible)continue;
                            string route=string.Join("/",path.Select(x=>x.Handle.ToString()));
                            if(clipped)throw new InvalidOperationException("Active XCLIP intersects a graphic path "+route+". Export using APXREVITPACK to clean the clip first.");
                            if(array)throw new InvalidOperationException("MINSERT graphics need individual INSERT instances: "+route);
                            if(graphics.Count>=1000)throw new InvalidOperationException("More than 1000 visible graphic instances.");
                            var local=GraphicAssets.Bounds(e,db);
                            var ux=Vector3d.XAxis.TransformBy(toWorld);var uy=Vector3d.YAxis.TransformBy(toWorld);
                            int axes=NestedGraphicPolicy.Axes(ux.X,ux.Y,ux.Z,uy.X,uy.Y,uy.Z);
                            if(depth>0&&axes==0)throw new InvalidOperationException("Tilted/skewed graphic cannot be represented by the current rectangular Revit image placement: "+route);
                            var bounds=WorldGraphicBounds(local,toWorld);
                            double w=bounds.MaxPoint.X-bounds.MinPoint.X,h=bounds.MaxPoint.Y-bounds.MinPoint.Y;
                            if(double.IsNaN(w)||double.IsInfinity(w)||double.IsNaN(h)||double.IsInfinity(h)||w<1e-8||h<1e-8)
                                throw new InvalidOperationException("Invalid transformed graphic bounds: "+route);
                            graphics.Add(new GraphicItem{
                                Id=id,Bounds=bounds,Handle=e.Handle.ToString(),Kind=e.GetType().Name,
                                Layer=layer,NativePath=depth==0||axes==1?OriginalRasterPath(tr,e,dir):null,
                                Path=new HashSet<ObjectId>(path),Route=route,ToWorld=toWorld,
                                RequiredLayers=required.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                                Nested=depth>0,AllowOriginal=depth==0||axes==1
                            });
                        }
                    }finally{required.RemoveAt(required.Count-1);path.RemoveAt(path.Count-1);}
                }
            }finally{stack.Remove(owner);}
        }
        Visit(modelId,Matrix3d.Identity,true,"0",false,false,0);
        return occurrences;
    }
    static Extents3d WorldGraphicBounds(Extents3d local,Matrix3d matrix){
        var a=local.MinPoint;var b=local.MaxPoint;
        var first=a.TransformBy(matrix);var result=new Extents3d(first,first);
        foreach(double x in new[]{a.X,b.X})foreach(double y in new[]{a.Y,b.Y})foreach(double z in new[]{a.Z,b.Z})
            result.AddPoint(new Point3d(x,y,z).TransformBy(matrix));
        return result;
    }
    static void IsolateGraphic(Transaction tr,Dictionary<ObjectId,bool> all,GraphicItem graphic){
        foreach(var item in all){
            if(item.Key.IsErased)continue;
            var e=(Entity)tr.GetObject(item.Key,OpenMode.ForRead);
            bool visible=NestedGraphicPolicy.Keep(graphic.Path,item.Key,item.Value);
            if(e.Visible!=visible){e= (Entity)tr.GetObject(item.Key,OpenMode.ForWrite,false,true);e.Visible=visible;}
            if(visible&&item.Key==graphic.Id&&e is Ole2Frame){
                var ole=(Ole2Frame)tr.GetObject(item.Key,OpenMode.ForWrite,false,true);ole.OutputQuality=2;
            }
        }
    }
    static void StripGraphicDefinitions(Database db,Transaction tr,Dictionary<ObjectId,bool> all,List<ObjectId> remove){
        var erased=new HashSet<ObjectId>(remove);
        foreach(var item in all){
            if(item.Key.IsErased)continue;
            var e=(Entity)tr.GetObject(item.Key,OpenMode.ForRead);
            if(erased.Contains(item.Key)){tr.GetObject(item.Key,OpenMode.ForWrite,false,true).Erase();continue;}
            if(e.Visible!=item.Value)((Entity)tr.GetObject(item.Key,OpenMode.ForWrite,false,true)).Visible=item.Value;
        }
        var residual=GraphicAssets.Scan(db,tr);
        if(residual.Counts.Count!=0)throw new InvalidOperationException("Geometry-only DWG still contains graphics: "+residual.Summary());
    }
    // A few AutoCAD/OLE providers cannot plot an OLE from within a block.
    // Fallback is a single native deep clone into Model Space on the scratch
    // DWG, only if its exact payload AND transformed rectangle can be verified.
    // Never use this to bypass an active clip or an unrepresentable transform.
    static void RenderNestedOleFallback(Document work,ObjectId modelId,GraphicItem graphic,
        Dictionary<ObjectId,bool> all,byte[] sourcePayload,string raw,string file,
        Point3d p0,Point3d p1,Point3d p2,double s){
        if(!graphic.Nested||graphic.Kind!="Ole2Frame"||!graphic.AllowOriginal||sourcePayload==null||sourcePayload.Length==0)
            throw new InvalidOperationException("Verified native OLE clone fallback is not available for this instance.");
        var db=work.Database;ObjectId cloneId=ObjectId.Null;
        try{
            using(var tr=db.TransactionManager.StartTransaction()){
                var map=new IdMapping();
                db.DeepCloneObjects(new ObjectIdCollection(new[]{graphic.Id}),modelId,map,false);
                var pair=map[graphic.Id];
                if(!pair.IsCloned||pair.Value.IsNull||pair.Value==graphic.Id)throw new InvalidOperationException("Native OLE deep clone failed.");
                cloneId=pair.Value;
                var clone=tr.GetObject(cloneId,OpenMode.ForWrite,false,true) as Ole2Frame;
                if(clone==null)throw new InvalidOperationException("Clone is not an OLE frame.");
                clone.TransformBy(graphic.ToWorld);
                clone.Layer=graphic.Layer;clone.Visible=true;clone.OutputQuality=2;
                var actual=GraphicAssets.Bounds(clone,db);
                double tolerance=Math.Max(1e-6,graphic.Bounds.MinPoint.DistanceTo(graphic.Bounds.MaxPoint)*1e-7);
                if(actual.MinPoint.DistanceTo(graphic.Bounds.MinPoint)>tolerance||actual.MaxPoint.DistanceTo(graphic.Bounds.MaxPoint)>tolerance)
                    throw new InvalidOperationException("Native OLE clone placement differs from nested instance.");
                foreach(var item in all){
                    if(item.Key.IsErased)continue;
                    var e=(Entity)tr.GetObject(item.Key,OpenMode.ForRead);
                    if(e.Visible)((Entity)tr.GetObject(item.Key,OpenMode.ForWrite,false,true)).Visible=false;
                }
                tr.Commit();
            }
            var clonePayload=NativeBitmap.ReadOlePayloads(db,true);
            if(!clonePayload.TryGetValue(cloneId.Handle.ToString(),out byte[] actualPayload)||!sourcePayload.SequenceEqual(actualPayload))
                throw new InvalidOperationException("Native OLE clone payload could not be verified.");
            DeleteWorkFile(raw);DeleteWorkFile(raw+".png");DeleteWorkFile(file);
            work.Editor.Regen();
            RenderGraphic(work,modelId,raw,p0,p1,p2,s);CropGraphic(raw,file,graphic.Bounds,p0,p1,p2,s);
        }finally{
            if(!cloneId.IsNull&&!cloneId.IsErased){
                using(var tr=db.TransactionManager.StartTransaction()){
                    tr.GetObject(cloneId,OpenMode.ForWrite,false,true).Erase();tr.Commit();
                }
            }
        }
    }
}
}
''')

# Replace the top-level-only inventory and render path. Anchor on stable exact
# code produced by the already green V1.14.8 build.
p=root/"src/RevitPack.cs";s=p.read_text(encoding="utf-8-sig")
old='sealed class GraphicItem {internal ObjectId Id;internal Extents3d Bounds;internal string Handle,Kind,Layer,NativePath;}'
new='''sealed class GraphicItem {
        internal ObjectId Id;internal Extents3d Bounds;internal string Handle,Kind,Layer,NativePath,Route;
        internal HashSet<ObjectId> Path;internal Matrix3d ToWorld;internal string[] RequiredLayers;
        internal bool Nested,AllowOriginal;
    }'''
assert s.count(old)==1;s=s.replace(old,new)
start=s.index("                    foreach(ObjectId id in model) {")
end=s.index("                    tr.Commit();",start)
assert "Nested graphics detected" in s[start:end]
s=s[:start]+'''                    int occurrences=CollectRevitGraphics(db,tr,modelId,dir,all,graphics,remove);
                    if(inv.Counts.Values.Sum()!=occurrences)
                        throw new InvalidOperationException("Graphic instance audit mismatch: expected "+inv.Summary()+"; visited "+occurrences+".");
                    work.Editor.WriteMessage("\\nAPX: "+occurrences+" graphic instance(s); "+graphics.Count+" visible; "+graphics.Count(g=>g.Nested)+" nested; "+remove.Count+" unique graphic definitions.");
'''+s[end:]
s=s.replace('activeImage=graphic.Handle+" "+graphic.Kind+" layer="+graphic.Layer;', 'activeImage=graphic.Route+" "+graphic.Kind+" layer="+graphic.Layer;')
old='foreach(var item in all){var e=(Entity)tr.GetObject(item.Key,OpenMode.ForWrite,false,true);e.Visible=item.Key==graphic.Id;if(e.Visible&&e is Ole2Frame ole)ole.OutputQuality=2;}'
assert s.count(old)==1;s=s.replace(old,'IsolateGraphic(tr,all,graphic);')
old='stage="render PNG";RenderGraphic(work,modelId,rawPlot,p0,p1,p2,s);\n                        stage="calibrate and crop PNG";CropGraphic(rawPlot,file,x,p0,p1,p2,s);'
assert s.count(old)==1;s=s.replace(old,'''try{
                            stage="render PNG";RenderGraphic(work,modelId,rawPlot,p0,p1,p2,s);
                            stage="calibrate and crop PNG";CropGraphic(rawPlot,file,x,p0,p1,p2,s);
                        }catch(SysException first){
                            if(!graphic.Nested||graphic.Kind!="Ole2Frame"||!graphic.AllowOriginal)throw;
                            stage="nested OLE native clone fallback";
                            olePayloads.TryGetValue(graphic.Handle,out byte[] originalPayload);
                            try{RenderNestedOleFallback(work,modelId,graphic,all,originalPayload,rawPlot,file,p0,p1,p2,s);}
                            catch(SysException second){throw new IOException("Nested render failed: "+first.Message+"; verified clone fallback failed: "+second.Message,second);}
                            work.Editor.WriteMessage("\\nAPX: nested OLE rendered via verified native clone: "+graphic.Route);
                        }''')
old='stage="recover verified OLE pixels";if(graphic.Kind=="Ole2Frame") {'
assert s.count(old)==1;s=s.replace(old,'stage="recover verified OLE pixels";if(graphic.Kind=="Ole2Frame"&&graphic.AllowOriginal) {')
old='new XAttribute("pixelsY",pixelsY)))'
assert s.count(old)==1;s=s.replace(old,'new XAttribute("pixelsY",pixelsY),new XAttribute("instancePath",graphic.Route),graphic.RequiredLayers.Select(l=>new XElement("requiresLayer",new XAttribute("name",l)))))')
# Render only visible images, but strip all reachable graphics (including hidden
# leaves); do not create calibration controls if no image is imported.
old='                    activeImage="";stage="prepare isolated geometry";'
assert s.count(old)==1;s=s.replace(old,'                }\n                if(remove.Count>0){\n'+old)
old='foreach(var item in all){var e=(Entity)tr.GetObject(item.Key,OpenMode.ForWrite,false,true);if(remove.Contains(item.Key))e.Erase();else e.Visible=item.Value;}'
assert s.count(old)==1;s=s.replace(old,'StripGraphicDefinitions(db,tr,all,remove);\n                        if(graphics.Count>0){')
old='if(GraphicAssets.Scan(db,tr).Counts.Count!=0)throw new InvalidOperationException("Geometry-only DWG still contains graphics.");tr.Commit();'
assert s.count(old)==1;s=s.replace(old,'}\n                        if(GraphicAssets.Scan(db,tr).Counts.Count!=0)throw new InvalidOperationException("Geometry-only DWG still contains graphics.");tr.Commit();')
p.write_text(s,encoding="utf-8")

# Import backwards-compatible optional layer ancestry: explicit layer subsets
# must not resurrect an image from an excluded parent INSERT layer.
edit("revit/SmartImport.cs",[
('sealed class Asset {internal string File,Layer,Quality;internal double X,Y,W,H;}',
 'sealed class Asset {internal string File,Layer,Quality;internal string[] RequiredLayers;internal double X,Y,W,H;}'),
('if(a.W<=0||a.H<=0)throw new InvalidDataException("Invalid image size.");',
 'a.RequiredLayers=n.Elements("requiresLayer").Select(k=>Attr(k,"name")).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();if(a.W<=0||a.H<=0)throw new InvalidDataException("Invalid image size.");'),
('p.Images.Where(a=>settings.Layers.Contains(a.Layer,StringComparer.OrdinalIgnoreCase)).ToList()',
 'p.Images.Where(a=>(a.RequiredLayers.Length==0?new[]{a.Layer}:a.RequiredLayers).All(layer=>settings.Layers.Contains(layer,StringComparer.OrdinalIgnoreCase))).ToList()')
])
# Host-independent regression policy. Native AutoCAD/Revit still required for OLE rendering.
edit("tests/DepthRegression.csproj",[
('<Compile Include="../src/ReplayCase.cs" Link="ReplayCase.cs"/>','<Compile Include="../src/ReplayCase.cs" Link="ReplayCase.cs"/><Compile Include="../src/NestedGraphicPolicy.cs" Link="NestedGraphicPolicy.cs"/>')
])
edit("tests/Program.cs",[
('        TestImportPreferences();',r'''        TestImportPreferences();
        Check(AP.Str.XClip.NestedGraphicPolicy.Axes(2,0,0,0,3,0)==1,"nested axis scale");
        Check(AP.Str.XClip.NestedGraphicPolicy.Axes(-2,0,0,0,3,0)==2,"nested mirror disables native byte recovery");
        Check(AP.Str.XClip.NestedGraphicPolicy.Axes(0,2,0,-3,0,0)==2,"nested right angle");
        Check(AP.Str.XClip.NestedGraphicPolicy.Axes(1,1,0,-1,1,0)==0,"nested oblique rectangle requires separate placement");
        Check(AP.Str.XClip.NestedGraphicPolicy.Axes(1,0,1,0,1,0)==0,"nested tilted image rejected");
        var route=new System.Collections.Generic.HashSet<long>{10,20,30};
        Check(AP.Str.XClip.NestedGraphicPolicy.Keep(route,10,true)&&AP.Str.XClip.NestedGraphicPolicy.Keep(route,30,true)&&!AP.Str.XClip.NestedGraphicPolicy.Keep(route,40,true)&&!AP.Str.XClip.NestedGraphicPolicy.Keep(route,20,false),"instance path visibility isolation");
        Check(!AP.Str.XClip.NestedGraphicPolicy.LayerSelected(new[]{"A","B"},new System.Collections.Generic.HashSet<string>{"B"}),"excluded INSERT parent excludes image");
''')
])
# Optional native command uses actual AutoCAD database and plot APIs; no
# customer file or proprietary asset is staged into GitHub.
write("src/NestedGraphicNativeTest.cs",r'''using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using App=Autodesk.AutoCAD.ApplicationServices.Application;
namespace AP.Str.XClip {
public partial class Entry {
    [CommandMethod("APXNESTEDTEST",CommandFlags.Session)]
    public void NestedGraphicSelfTest(){
        var original=App.DocumentManager.MdiActiveDocument;if(original==null)return;
        string folder=Path.Combine(Path.GetTempPath(),"APX_NESTED_TEST_"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string png=Path.Combine(folder,"source.png"),dwg=Path.Combine(folder,"nested.dwg");
        var previous=HostApplicationServices.WorkingDatabase;
        try{
            using(var bmp=new System.Drawing.Bitmap(400,300)){
                using(var g=System.Drawing.Graphics.FromImage(bmp)){
                    g.Clear(System.Drawing.Color.White);
                    g.FillRectangle(System.Drawing.Brushes.Blue,0,0,200,150);
                    g.FillRectangle(System.Drawing.Brushes.Red,200,150,200,150);
                }
                bmp.Save(png,System.Drawing.Imaging.ImageFormat.Png);
            }
            using(var db=new Database(true,true)){
                HostApplicationServices.WorkingDatabase=db;
                using(var tx=db.TransactionManager.StartTransaction()){
                    var imageDictId=RasterImageDef.GetImageDictionary(db);
                    if(imageDictId.IsNull)imageDictId=RasterImageDef.CreateImageDictionary(db);
                    var dict=(DBDictionary)tx.GetObject(imageDictId,OpenMode.ForWrite);
                    var def=new RasterImageDef{SourceFileName=png};def.Load();
                    dict.SetAt("APX_NESTED_RASTER",def);tx.AddNewlyCreatedDBObject(def,true);
                    var table=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
                    var leaf=new BlockTableRecord{Name="APX_TEST_LEAF"};table.Add(leaf);tx.AddNewlyCreatedDBObject(leaf,true);
                    var image=new RasterImage();image.SetDatabaseDefaults(db);image.ImageDefId=def.ObjectId;
                    image.Orientation=new CoordinateSystem3d(new Point3d(10,20,0),new Vector3d(40,0,0),new Vector3d(0,30,0));
                    leaf.AppendEntity(image);tx.AddNewlyCreatedDBObject(image,true);RasterImage.EnableReactors(true);image.AssociateRasterDef(def);image.ShowImage=true;image.Brightness=60;
                    var line=new Line(new Point3d(0,0,0),new Point3d(60,60,0));leaf.AppendEntity(line);tx.AddNewlyCreatedDBObject(line,true);
                    var outer=new BlockTableRecord{Name="APX_TEST_OUTER"};table.Add(outer);tx.AddNewlyCreatedDBObject(outer,true);
                    var innerRef=new BlockReference(new Point3d(100,200,0),leaf.ObjectId){ScaleFactors=new Scale3d(2)};
                    outer.AppendEntity(innerRef);tx.AddNewlyCreatedDBObject(innerRef,true);
                    var model=(BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForWrite);
                    foreach(double x in new[]{1000.0,2000.0,3000.0}){
                        var outerRef=new BlockReference(new Point3d(x,500,0),outer.ObjectId){ScaleFactors=new Scale3d(3)};
                        model.AppendEntity(outerRef);tx.AddNewlyCreatedDBObject(outerRef,true);
                        if(x==3000)outerRef.Visible=false;
                    }
                    tx.Commit();
                }
                db.SaveAs(dwg,DwgVersion.Current);
            }
            HostApplicationServices.WorkingDatabase=previous;
            string before=ReplayHash(dwg),report=BuildRevitPack(original,dwg);
            PackIntegrity.VerifyPublished(dwg,dwg+".apxrevit.xml");
            var manifest=XDocument.Load(dwg+".apxrevit.xml").Root;
            var rows=manifest.Elements("image").OrderBy(e=>(double)e.Attribute("x")).ToArray();
            if(rows.Length!=2)throw new InvalidOperationException("Expected two visible images from one shared nested definition.");
            for(int i=0;i<2;i++){
                double x=1360+i*1000,y=1220,w=240,h=180;
                if(Math.Abs((double)rows[i].Attribute("x")-x)>1e-5||Math.Abs((double)rows[i].Attribute("y")-y)>1e-5||
                   Math.Abs((double)rows[i].Attribute("width")-w)>1e-5||Math.Abs((double)rows[i].Attribute("height")-h)>1e-5)
                    throw new InvalidOperationException("Nested WCS coordinate regression.");
            }
            if((string)rows[0].Attribute("instancePath")== (string)rows[1].Attribute("instancePath"))throw new InvalidOperationException("Instance paths are not unique.");
            if(ReplayHash(dwg)!=before)throw new IOException("Nested source was changed.");
            string geometry=Path.Combine(folder,(string)manifest.Attribute("folder"),(string)manifest.Attribute("geometry"));
            using(var db=new Database(false,true)){
                db.ReadDwgFile(geometry,FileOpenMode.OpenForReadAndAllShare,false,null);db.CloseInput(true);
                using(var tx=db.TransactionManager.StartTransaction()){
                    if(GraphicAssets.Scan(db,tx).Counts.Count!=0)throw new InvalidOperationException("Nested graphics remain in geometry.");
                    var table=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForRead);
                    var leaf=(BlockTableRecord)tx.GetObject(table["APX_TEST_LEAF"],OpenMode.ForRead);
                    if(!leaf.Cast<ObjectId>().Any(id=>!id.IsErased&&tx.GetObject(id,OpenMode.ForRead) is Line))
                        throw new InvalidOperationException("Unrelated line removed from nested definition.");
                    tx.Commit();
                }
            }
            File.WriteAllText(Path.Combine(folder,"PASS.txt"),report);
            original.Editor.WriteMessage("\nAPXNESTEDTEST PASS: nested instance count, WCS transform, visibility, geometry retention and source SHA-256. "+folder);
        }catch(System.Exception ex){
            File.WriteAllText(Path.Combine(folder,"FAIL.txt"),ex.ToString());
            original.Editor.WriteMessage("\nAPXNESTEDTEST FAIL: "+ex.Message+"\n"+folder);
        }finally{HostApplicationServices.WorkingDatabase=previous;}
    }
}
}
''')
edit("PackageContents.xml",[
('<Command Global="APXVERSION" Local="APXVERSION"/>','<Command Global="APXVERSION" Local="APXVERSION"/><Command Global="APXNESTEDTEST" Local="APXNESTEDTEST"/>')
])
for file in ("BUILD_MSI.ps1","src/AP.Str.XClip.csproj","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.14.8" in s;p.write_text(s.replace("1.14.8","1.14.9"),encoding="utf-8")
print("Applied V1.14.9: nested instance discovery, WCS placement, isolated native rendering, verified OLE fallback, geometry-only removal.")
