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

write("src/HatchDotPolicy.cs",r'''using System;
using System.Collections.Generic;
namespace AP.Str.XClip {
internal static class HatchDotPolicy {
    internal static double MillimetersPerUnit(int insunits){
        switch(insunits){
            case 1:return 25.4;case 2:return 304.8;case 3:return 1609344;
            case 4:return 1;case 5:return 10;case 6:return 1000;case 7:return 1000000;
            case 8:return .0000254;case 9:return .0254;case 10:return 914.4;
            case 11:return .0000001;case 12:return .000001;case 13:return .001;
            case 14:return 100;case 15:return 10000;case 16:return 100000;
            case 17:return 1e12;case 18:return 149597870700000;case 19:return 9.4607304725808e18;
            case 20:return 3.08567758149137e19;case 21:return 1200000.0/3937;
            case 22:return 100000.0/3937;case 23:return 3600000.0/3937;
            case 24:return 6336000000.0/3937;
            default:return 1; // matches the existing unitless Revit Pack convention
        }
    }
    internal static double Target(double mmPerUnit,double minScale){
        double d=1.6/(mmPerUnit*minScale);
        if(double.IsNaN(d)||double.IsInfinity(d)||d<=0)throw new ArgumentException("Invalid dot unit/scale.");
        return d;
    }
    internal static double Diameter(double target,double spacing){
        if(double.IsNaN(spacing)||spacing<=0)throw new ArgumentException("Invalid dot spacing.");
        return Math.Min(target,spacing*.30);
    }
    // Uniform grid, bounded lookups. Duplicate centers remain at the exact
    // original position; closely spaced distinct centers limit glyph diameter.
    internal sealed class Neighbors {
        readonly double cell;readonly Dictionary<Tuple<long,long>,List<Tuple<double,double>>> grid=new Dictionary<Tuple<long,long>,List<Tuple<double,double>>>();
        internal Neighbors(double target){cell=target/.30;}
        Tuple<long,long> Key(double x,double y){
            double a=Math.Floor(x/cell),b=Math.Floor(y/cell);
            if(double.IsNaN(a)||double.IsNaN(b)||Math.Abs(a)>9e15||Math.Abs(b)>9e15)throw new ArgumentException("Dot coordinate outside spatial grid range.");
            return Tuple.Create((long)a,(long)b);
        }
        internal void Add(double x,double y){
            var k=Key(x,y);if(!grid.TryGetValue(k,out var list)){list=new List<Tuple<double,double>>();grid[k]=list;}
            list.Add(Tuple.Create(x,y));
        }
        internal double Nearest(double x,double y){
            var k=Key(x,y);double best=cell;int checkedCount=0;
            for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++){
                if(!grid.TryGetValue(Tuple.Create(k.Item1+dx,k.Item2+dy),out var list))continue;
                foreach(var p in list){
                    if(++checkedCount>2048)throw new InvalidOperationException("Dot density exceeds safe neighborhood budget.");
                    double xx=x-p.Item1,yy=y-p.Item2,d=Math.Sqrt(xx*xx+yy*yy);
                    if(d>cell*1e-9&&d<best)best=d;
                }
            }
            return best;
        }
    }
}
}
''')
write("src/RevitDotGlyphs.cs",r'''using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
namespace AP.Str.XClip {
internal static class RevitDotGlyphs {
    internal static bool IsFinite(Point3d p)=>!double.IsNaN(p.X)&&!double.IsNaN(p.Y)&&!double.IsNaN(p.Z)&&!double.IsInfinity(p.X)&&!double.IsInfinity(p.Y)&&!double.IsInfinity(p.Z);
    internal static Point3d Center(Entity e){
        if(e is DBPoint dot)return dot.Position;
        if(e is Line line)return line.StartPoint+(line.EndPoint-line.StartPoint)*.5;
        throw new InvalidOperationException("Unsupported hatch dot source.");
    }
    internal static bool NeedsGlyph(Entity e,double target){
        if(e is DBPoint)return true;
        if(e is Line line)return line.Length<target*.5;
        throw new InvalidOperationException("Unsupported native hatch stroke "+e.GetType().Name);
    }
    internal static Solid Make(Entity source,double diameter){
        var p=Center(source);
        if(!IsFinite(p)||double.IsNaN(diameter)||double.IsInfinity(diameter)||diameter<=0)throw new InvalidOperationException("Invalid dot glyph.");
        Vector3d u=Vector3d.XAxis;
        double length=diameter;
        if(source is Line l){
            var v=l.EndPoint-l.StartPoint;
            if(Math.Abs(v.Z)>Math.Max(1e-10,v.Length*1e-8))throw new InvalidOperationException("Non-planar short hatch line.");
            if(v.Length>1e-10){u=v.GetNormal();length=Math.Max(length,v.Length);}
        }
        var n=Vector3d.ZAxis.CrossProduct(u).GetNormal();
        var a=p-u*(length*.5);var b=p+n*(diameter*.5);
        var c=p-n*(diameter*.5);var d=p+u*(length*.5);
        // 2D SOLID vertex ordering: 0,1,3,2. A filled diamond has an
        // explicit nonzero area and retains the original point center.
        if(a.DistanceTo(d)<=0||b.DistanceTo(c)<=0)throw new InvalidOperationException("Glyph below coordinate precision.");
        var glyph=new Solid(a,b,c,d);
        try{glyph.SetPropertiesFrom(source);glyph.Visible=source.Visible;return glyph;}
        catch{glyph.Dispose();throw;}
    }
}
}
''')

p=root/"src/RevitHatchFidelity.cs";s=p.read_text(encoding="utf-8-sig")
def rep(a,b):
    global s
    assert s.count(a)==1,(a[:120],s.count(a))
    s=s.replace(a,b,1)
rep('internal int Converted,Strokes,Preserved,Unconverted;','internal int Converted,Strokes,Preserved,Unconverted,DotGlyphs,ExistingPoints,SmallGlyphs;')
rep('+" vector strokes; "+Preserved','+" vector strokes, "+DotGlyphs+" dot/short-stroke glyph(s); "+ExistingPoints+" existing point glyph(s); "+SmallGlyphs+" density-limited small glyph(s); "+Preserved')
a=s.index('    static void Collect(');b=s.index('        foreach(var id in ids){',a)
s=s[:a]+r'''    // Collect each reachable definition once, but calculate the smallest
    // insertion scale over all paths. Geometry in shared blocks stays shared.
    static void Collect(Transaction tr,ObjectId owner,Dictionary<ObjectId,double> scales,
        HashSet<ObjectId> first,List<ObjectId> ids,List<ObjectId> points,double scale,int depth){
        if(depth>64||double.IsNaN(scale)||double.IsInfinity(scale)||scale<=0)
            throw new InvalidOperationException("Hatch traversal scale/nesting limit.");
        if(scales.TryGetValue(owner,out double prior)&&scale>=prior)return;
        scales[owner]=scale;
        var block=(BlockTableRecord)tr.GetObject(owner,OpenMode.ForRead);
        if(block.IsFromExternalReference||block.IsDependent)return;
        bool add=first.Add(owner);
        foreach(ObjectId id in block){
            if(id.IsErased)continue;
            var entity=tr.GetObject(id,OpenMode.ForRead) as Entity;
            if(entity is Hatch){if(add)ids.Add(id);}
            else if(entity is DBPoint||(entity is Line tiny&&tiny.Length<=1e-9)){if(add)points.Add(id);}
            else if(entity is BlockReference b){
                var f=b.ScaleFactors;double min=Math.Min(Math.Abs(f.X),Math.Abs(f.Y));
                Collect(tr,b.BlockTableRecord,scales,first,ids,points,scale*min,depth+1);
            }
            if(ids.Count>100000||points.Count>750000)throw new InvalidOperationException("Hatch traversal count limit.");
        }
    }
    internal static RevitHatchReport Apply(Database db,ObjectId modelId){
        var report=new RevitHatchReport();var ids=new List<ObjectId>();var points=new List<ObjectId>();
        var scales=new Dictionary<ObjectId,double>();
        using(var tr=db.TransactionManager.StartTransaction()){
            Collect(tr,modelId,scales,new HashSet<ObjectId>(),ids,points,1,0);tr.Commit();
        }
        double mm=HatchDotPolicy.MillimetersPerUnit((int)db.Insunits);
'''+s[b:]
rep('List<Entity> strokes=null;string label=id.Handle.ToString();','List<Entity> strokes=null;var glyphs=new List<Entity>();string label=id.Handle.ToString();int small=0;')
a=s.index('                    // Revit may omit DBPoint/zero-length strokes.')
b=s.index('                    order.MoveBelow(appended,h.ObjectId);',a)
s=s[:a]+r'''                    if(strokes.Any(e=>!(e is Line)&&!(e is DBPoint)))throw new InvalidOperationException("Unsupported native pattern stroke.");
                    double scale=scales[h.OwnerId],target=HatchDotPolicy.Target(mm,scale);
                    var dotStrokes=strokes.Where(e=>RevitDotGlyphs.NeedsGlyph(e,target)).ToArray();
                    if(dotStrokes.Length>0&&(Math.Abs(h.Normal.X)>1e-8||Math.Abs(h.Normal.Y)>1e-8||h.Normal.Z<=0))
                        throw new InvalidOperationException("Non-XY hatch dot conversion not certified.");
                    var neighbors=new HatchDotPolicy.Neighbors(target);
                    foreach(var e in dotStrokes){var p=RevitDotGlyphs.Center(e);neighbors.Add(p.X,p.Y);}
                    var owner=(BlockTableRecord)tr.GetObject(h.OwnerId,OpenMode.ForWrite);
                    var order=(DrawOrderTable)tr.GetObject(owner.DrawOrderTableId,OpenMode.ForWrite);
                    var appended=new ObjectIdCollection();
                    foreach(var stroke in strokes){
                        Entity output=stroke;
                        if(RevitDotGlyphs.NeedsGlyph(stroke,target)){
                            var p=RevitDotGlyphs.Center(stroke);
                            double diameter=HatchDotPolicy.Diameter(target,neighbors.Nearest(p.X,p.Y));
                            if(diameter*mm*scale<1.2)small++;
                            output=RevitDotGlyphs.Make(stroke,diameter);glyphs.Add(output);
                        }else if(stroke is Line l&&(!Finite(l.StartPoint)||!Finite(l.EndPoint)))
                            throw new InvalidOperationException("Nonfinite hatch stroke.");
                        output.Visible=h.Visible;output.LinetypeId=db.ContinuousLinetype;
                        owner.AppendEntity(output);tr.AddNewlyCreatedDBObject(output,true);appended.Add(output.ObjectId);
                    }
'''+s[b:]
rep('report.Converted++;report.Strokes+=strokes.Count;','report.Converted++;report.Strokes+=strokes.Count;report.DotGlyphs+=glyphs.Count;report.SmallGlyphs+=small;')
rep('if(strokes!=null)foreach(var stroke in strokes)try{stroke.Dispose();}catch(System.Exception){}','if(strokes!=null)foreach(var stroke in strokes)try{stroke.Dispose();}catch(System.Exception){}\n                foreach(var glyph in glyphs)try{glyph.Dispose();}catch(System.Exception){}')
rep('        return report;\n    }\n}',r'''        // XCLIP may have already exploded a crossing hatch to DBPoints before
        // this stage. Retain the actual point entities and add explicit visible
        // marks only in this disposable geometry database.
        foreach(var group in GroupPoints(db,points)){
            try{
                using(var tr=db.TransactionManager.StartTransaction()){
                    double scale=scales[group.Key],target=HatchDotPolicy.Target(mm,scale);
                    var neighbors=new HatchDotPolicy.Neighbors(target);
                    var existing=group.Value.Select(id=>(Entity)tr.GetObject(id,OpenMode.ForRead)).Where(e=>e.Visible).ToArray();
                    foreach(var point in existing){var p=RevitDotGlyphs.Center(point);neighbors.Add(p.X,p.Y);}
                    if(existing.Length>30000||report.Strokes+report.ExistingPoints+existing.Length>Total)throw new InvalidOperationException("Existing point glyph budget exceeded.");
                    var owner=(BlockTableRecord)tr.GetObject(group.Key,OpenMode.ForWrite);
                    var order=(DrawOrderTable)tr.GetObject(owner.DrawOrderTableId,OpenMode.ForWrite);
                    int small=0;
                    foreach(var point in existing){
                        var p=RevitDotGlyphs.Center(point);double diameter=HatchDotPolicy.Diameter(target,neighbors.Nearest(p.X,p.Y));
                        if(diameter*mm*scale<1.2)small++;
                        using(var glyph=RevitDotGlyphs.Make(point,diameter)){
                            glyph.LinetypeId=db.ContinuousLinetype;
                            owner.AppendEntity(glyph);tr.AddNewlyCreatedDBObject(glyph,true);
                            order.MoveBelow(new ObjectIdCollection(new[]{glyph.ObjectId}),point.ObjectId);
                        }
                    }
                    tr.Commit();report.ExistingPoints+=existing.Length;report.SmallGlyphs+=small;
                }
            }catch(System.Exception ex){
                report.Unconverted++;
                if(report.Notes.Count<40)report.Notes.Add("Existing points retained without glyph: "+ex.Message);
            }
        }
        if(report.SmallGlyphs>0&&report.Notes.Count<40)report.Notes.Add("Density-limited glyphs may remain below Revit display tolerance; no forced enlargement or merged fill.");
        return report;
    }
    static Dictionary<ObjectId,List<ObjectId>> GroupPoints(Database db,List<ObjectId> ids){
        var groups=new Dictionary<ObjectId,List<ObjectId>>();
        using(var tr=db.TransactionManager.StartTransaction()){
            foreach(var id in ids){
                if(id.IsErased)continue;
                var p=(Entity)tr.GetObject(id,OpenMode.ForRead);
                if(!groups.TryGetValue(p.OwnerId,out var group)){group=new List<ObjectId>();groups[p.OwnerId]=group;}
                group.Add(id);
            }
            tr.Commit();
        }
        return groups;
    }
}''')
p.write_text(s,encoding="utf-8")
edit("src/RevitPack.cs",[
('if(hatchReport.Converted>0&&geometry.Length==0)','if((hatchReport.Converted>0||hatchReport.ExistingPoints>0)&&geometry.Length==0)'),
('new XAttribute("hatchStrokes",hatchReport.Strokes),','new XAttribute("hatchStrokes",hatchReport.Strokes),new XAttribute("hatchDotGlyphs",hatchReport.DotGlyphs),new XAttribute("existingPointGlyphs",hatchReport.ExistingPoints),new XAttribute("smallDotGlyphs",hatchReport.SmallGlyphs),')
])
# Preserve existing native ANSI31 fixture, add exact center/area checks and a
# real native dotted pattern test that can be run on installed AutoCAD.
edit("src/RevitHatchNativeTest.cs",[
('                var report=RevitHatchFidelity.Apply(db,modelId);',r'''                using(var tx=db.TransactionManager.StartTransaction()){
                    var model=(BlockTableRecord)tx.GetObject(modelId,OpenMode.ForWrite);
                    var point=new DBPoint(new Point3d(400,100,0));point.SetDatabaseDefaults(db);model.AppendEntity(point);tx.AddNewlyCreatedDBObject(point,true);
                    var zero=new Line(new Point3d(410,100,0),new Point3d(410,100,0));zero.SetDatabaseDefaults(db);model.AppendEntity(zero);tx.AddNewlyCreatedDBObject(zero,true);
                    tx.Commit();
                }
                var report=RevitHatchFidelity.Apply(db,modelId);'''),
('if(entities.Length!=report.Strokes||entities.Any(e=>!(e is Line)))throw new InvalidOperationException("Hatch-only geometry mismatch.");',
r'''if(report.ExistingPoints!=2||entities.Length!=report.Strokes+4||entities.Count(e=>e is DBPoint)!=1||entities.Count(e=>e is Solid)!=2)
                        throw new InvalidOperationException("Hatch/point geometry mismatch.");
                    var glyph=entities.OfType<Solid>().OrderBy(e=>e.GeometricExtents.MinPoint.X).First();var bounds=glyph.GeometricExtents;
                    var center=bounds.MinPoint+(bounds.MaxPoint-bounds.MinPoint)*.5;
                    if(center.DistanceTo(new Point3d(400,100,0))>1e-7||bounds.MinPoint.DistanceTo(bounds.MaxPoint)<=0)
                        throw new InvalidOperationException("Dot glyph position or size mismatch.");''')
])
edit("tests/DepthRegression.csproj",[
('<Compile Include="../src/ReplayCase.cs" Link="ReplayCase.cs"/>','<Compile Include="../src/ReplayCase.cs" Link="ReplayCase.cs"/><Compile Include="../src/HatchDotPolicy.cs" Link="HatchDotPolicy.cs"/>')
])
edit("tests/Program.cs",[
('        TestImportPreferences();',r'''        TestImportPreferences();
        Check(Math.Abs(HatchDotPolicy.Target(HatchDotPolicy.MillimetersPerUnit(4),1)-1.6)<1e-9,"dot physical size in mm");
        Check(Math.Abs(HatchDotPolicy.Target(HatchDotPolicy.MillimetersPerUnit(1),2)*25.4*2-1.6)<1e-9,"dot physical size in inches and scaled block");
        Check(Math.Abs(HatchDotPolicy.Diameter(1.6,2)-.6)<1e-9,"dense dots bounded by spacing");
        var dotNeighbors=new HatchDotPolicy.Neighbors(1.6);
        dotNeighbors.Add(-1,0);dotNeighbors.Add(-1,0);dotNeighbors.Add(1,0);dotNeighbors.Add(100,100);
        Check(Math.Abs(dotNeighbors.Nearest(-1,0)-2)<1e-9,"dot nearest center includes adjacent grid cells and ignores duplicate centers");
        Check(Math.Abs(dotNeighbors.Nearest(100,100)-1.6/.30)<1e-9,"isolated dot default diameter");
''')
])
for file in ("BUILD_MSI.ps1","src/AP.Str.XClip.csproj","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.15.2" in s;p.write_text(s.replace("1.15.2","1.15.3"),encoding="utf-8")
print("Applied V1.15.3: hatch point/short-stroke vector glyphs and existing DBPoint preservation.")
