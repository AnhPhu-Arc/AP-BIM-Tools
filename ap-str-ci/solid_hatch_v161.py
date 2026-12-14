"""V1.16.1: independent planar solid-hatch boundary bypass.
Keep V1.16.0 pattern conversion and display layer transactions unchanged.
Only convert audited non-gradient solid HATCH on the disposable Revit copy.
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

# Scanline decomposition uses all vertices as strip events. Pair crossings
# by parity; no fan triangulation across holes or guessed missing boundaries.
edit("src/StoredHatchPolicy.cs",[
('    internal static double ParityArea(List<List<P>> loops){',r'''    internal struct FillStrip {
        internal P A,B,C,D;
        internal FillStrip(P a,P b,P c,P d){A=a;B=b;C=c;D=d;}
        internal double Area=>Math.Abs((B.X-A.X)+(D.X-C.X))*(C.Y-A.Y)*.5;
    }
    sealed class FillEdge {
        internal P A,B;
        internal double At(double y)=>A.X+(B.X-A.X)*(y-A.Y)/(B.Y-A.Y);
    }
    internal static List<FillStrip> SolidStrips(List<List<P>> loops,int limit){
        if(loops.Count==0||loops.Any(l=>l.Count<3)||limit<1)throw new InvalidDataException("Invalid solid hatch rings.");
        var vertices=loops.SelectMany(l=>l).ToArray();
        if(vertices.Length>20000||vertices.Any(p=>!Finite(p.X)||!Finite(p.Y)))throw new InvalidDataException("Solid hatch boundary budget/nonfinite point.");
        var origin=vertices[0];
        var local=loops.Select(r=>r.Select(p=>p.Minus(origin)).ToArray()).ToArray();
        var levels=local.SelectMany(r=>r).Select(p=>p.Y).Distinct().OrderBy(y=>y).ToArray();
        var edges=new List<FillEdge>();
        foreach(var r in local)for(int i=0,j=r.Length-1;i<r.Length;j=i++){
            var a=r[j];var b=r[i];if(a.Y==b.Y)continue;
            edges.Add(a.Y<b.Y?new FillEdge{A=a,B=b}:new FillEdge{A=b,B=a});
        }
        if((long)levels.Length*edges.Count>30000000)throw new InvalidDataException("Solid hatch intersection budget.");
        var result=new List<FillStrip>();
        for(int i=1;i<levels.Length;i++){
            double low=levels[i-1],high=levels[i],mid=low+(high-low)*.5;
            if(high<=low)continue;
            if(mid<=low||mid>=high)throw new InvalidDataException("Solid hatch strip below numeric precision.");
            var active=edges.Where(e=>e.A.Y<=mid&&e.B.Y>mid).OrderBy(e=>e.At(mid)).ToArray();
            if(active.Length%2!=0)throw new InvalidDataException("Unconnected solid hatch boundary.");
            // Ensure adjacent crossing order is stable at both strip ends.
            // Intersections inside the strip would invalidate parity pairing.
            for(int j=1;j<active.Length;j++){
                if(active[j-1].At(low)>active[j].At(low)+1e-9||active[j-1].At(high)>active[j].At(high)+1e-9)
                    throw new InvalidDataException("Crossing solid hatch edges.");
            }
            for(int j=0;j<active.Length;j+=2){
                double l0=active[j].At(low),r0=active[j+1].At(low),l1=active[j].At(high),r1=active[j+1].At(high);
                if(r0<l0)r0=l0;if(r1<l1)r1=l1;
                var strip=new FillStrip(new P(l0,low),new P(r0,low),new P(l1,high),new P(r1,high));
                if(strip.Area<=0)continue;
                if(!Finite(strip.Area)||result.Count>=limit)throw new InvalidDataException("Solid hatch mesh budget.");
                result.Add(new FillStrip(strip.A.Plus(origin),strip.B.Plus(origin),strip.C.Plus(origin),strip.D.Plus(origin)));
            }
        }
        if(result.Count==0)throw new InvalidDataException("No solid hatch mesh produced.");
        return result;
    }
    internal static double ParityArea(List<List<P>> loops){''')
])
edit("src/StoredHatchFallback.cs",[
('    static List<List<P>> Loops(Hatch h,double tol){','    internal static List<List<P>> Loops(Hatch h,double tol){')
])
(root/"src"/"SolidHatchGeometry.cs").write_text(r'''using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using P=AP.Str.XClip.StoredHatchPolicy.P;
namespace AP.Str.XClip {
internal static class SolidHatchGeometry {
    const int PerFill=40000,Total=200000;
    static Point3d At(P p,Hatch h,Matrix3d ocs)=>new Point3d(p.X,p.Y,h.Elevation).TransformBy(ocs);
    internal static void Apply(Database db,RevitHatchReport report,Dictionary<ObjectId,double> scales){
        // The pattern stage has already committed; only untouched fill HATCH
        // candidates are inspected. Every fill has its own transaction.
        var ids=report.DisplayCandidates.ToArray();
        foreach(var id in ids){
            var replacements=new ObjectIdCollection();
            string label=id.Handle.ToString();
            bool fill=false;
            try{
                using(var tx=db.TransactionManager.StartTransaction()){
                    if(id.IsErased)continue;
                    var e=tx.GetObject(id,OpenMode.ForRead) as Hatch;
                    if(e==null)continue;
                    if(e.IsGradient){
                        report.GradientRetained++;
                        if(report.Notes.Count<400)report.Notes.Add("Gradient "+label+" retained without changing colors.");
                        continue;
                    }
                    if(!string.Equals(e.PatternName,"SOLID",StringComparison.OrdinalIgnoreCase))continue;
                    fill=true;
                    double mm=HatchDotPolicy.MillimetersPerUnit((int)db.Insunits),scale=scales[e.OwnerId];
                    if(Math.Abs(e.Normal.X)>1e-8||Math.Abs(e.Normal.Y)>1e-8||Math.Abs(e.Normal.Z)<1e-8)
                        throw new InvalidDataException("Solid hatch is not in an XY plane.");
                    if(!e.BackgroundColor.IsNone)throw new InvalidDataException("Explicit background fill requires native composition.");
                    double area=e.Area;
                    if(double.IsNaN(area)||double.IsInfinity(area)||area<=0)throw new InvalidDataException("Invalid native solid hatch area.");
                    double tol=Math.Min(.005/(mm*scale),Math.Sqrt(area)*1e-5);
                    if(tol<=0||double.IsNaN(tol)||double.IsInfinity(tol))throw new InvalidDataException("Invalid fill tolerance.");
                    int style=e.HatchStyle==HatchStyle.Normal?0:e.HatchStyle==HatchStyle.Outer?1:e.HatchStyle==HatchStyle.Ignore?2:-1;
                    var loops=StoredHatchPolicy.SelectIslandLoops(StoredHatchFallback.Loops(e,tol),style);
                    var strips=StoredHatchPolicy.SolidStrips(loops,Math.Min(PerFill,Total-report.SolidPieces));
                    double polygonArea=StoredHatchPolicy.ParityArea(loops),meshArea=strips.Sum(s=>s.Area);
                    if(Math.Abs(polygonArea-area)>Math.Max(area*.0005,tol*tol*4)||
                       Math.Abs(meshArea-polygonArea)>Math.Max(polygonArea*1e-8,tol*tol))
                        throw new InvalidDataException("Solid hatch polygon/mesh area verification failed: native="+area+" polygon="+polygonArea+" mesh="+meshArea);
                    var owner=(BlockTableRecord)tx.GetObject(e.OwnerId,OpenMode.ForWrite);
                    var order=(DrawOrderTable)tx.GetObject(owner.DrawOrderTableId,OpenMode.ForWrite);
                    var ocs=Matrix3d.PlaneToWorld(e.Normal);
                    foreach(var s in strips){
                        var a=At(s.A,e,ocs);var b=At(s.B,e,ocs);var c=At(s.C,e,ocs);var d=At(s.D,e,ocs);
                        // AutoCAD SOLID corner order is 0,1,3,2. A collapsed
                        // edge must use the native three-vertex convention.
                        Solid piece;
                        if(a.DistanceTo(b)==0)piece=new Solid(a,d,c,c);
                        else if(c.DistanceTo(d)==0)piece=new Solid(a,b,c,c);
                        else piece=new Solid(a,b,c,d);
                        using(piece){
                            piece.SetPropertiesFrom(e);
                            piece.Visible=e.Visible;
                            owner.AppendEntity(piece);tx.AddNewlyCreatedDBObject(piece,true);
                            replacements.Add(piece.ObjectId);
                        }
                    }
                    order.MoveBelow(replacements,id);
                    var writable=(Hatch)tx.GetObject(id,OpenMode.ForWrite,false,true);
                    writable.Erase();
                    tx.Commit();
                }
                report.SolidConverted++;report.SolidPieces+=replacements.Count;
                report.DisplayCandidates.Remove(id);
                foreach(ObjectId piece in replacements){report.DisplayCandidates.Add(piece);report.FillPieces.Add(piece);}
                if(report.Notes.Count<400)report.Notes.Add("Solid hatch "+label+" bypassed native hatch import using "+replacements.Count+" area-verified planar SOLID pieces.");
            }catch(System.Exception ex){
                if(fill){report.SolidRetained++;report.Notes.Add("Solid hatch "+label+" retained; mesh transaction rolled back: "+ex.Message);}
            }
        }
    }
}
}
''',encoding="utf-8")
edit("src/RevitHatchFidelity.cs",[
('    internal int DisplayFailures;', '''    internal int DisplayFailures;
    internal int SolidConverted,SolidPieces,SolidRetained,GradientRetained;
    internal readonly HashSet<ObjectId> FillPieces=new HashSet<ObjectId>();'''),
('        HatchDisplayLayers.Apply(db,report);',
 '''        SolidHatchGeometry.Apply(db,report,scales);
        HatchDisplayLayers.Apply(db,report);''')
])
edit("src/HatchDisplayLayers.cs",[
('string kind=e is Hatch?"F":e is Line?"V":"D";',
 'string kind=e is Hatch||report.FillPieces.Contains(id)?"F":e is Line?"V":"D";')
])
edit("src/RevitPack.cs",[
('new XAttribute("hatchEngine","1.16.0"),new XAttribute("hatchDisplayFailures",hatchReport.DisplayFailures)',
 'new XAttribute("hatchEngine","1.16.1"),new XAttribute("hatchDisplayFailures",hatchReport.DisplayFailures),new XAttribute("solidHatchConverted",hatchReport.SolidConverted),new XAttribute("solidHatchPieces",hatchReport.SolidPieces),new XAttribute("solidHatchRetained",hatchReport.SolidRetained),new XAttribute("gradientHatchRetained",hatchReport.GradientRetained)'),
('hatchReport.Converted>0||hatchReport.ExistingPoints>0||hatchReport.DisplayLayers.Count>0',
 'hatchReport.Converted>0||hatchReport.ExistingPoints>0||hatchReport.DisplayLayers.Count>0||hatchReport.SolidConverted>0')
])
edit("revit/SmartImport.cs",[
('p.HatchStatus+=", display failures="+displayFailures;',
 '''int solidConverted=(int?)root.Attribute("solidHatchConverted")??0,solidPieces=(int?)root.Attribute("solidHatchPieces")??0;
            int solidRetained=(int?)root.Attribute("solidHatchRetained")??0,gradientRetained=(int?)root.Attribute("gradientHatchRetained")??0;
            p.HatchIncomplete=p.HatchIncomplete||solidRetained>0;
            p.HatchStatus+=", display failures="+displayFailures+"\\nSolid hatch bypass: "+solidConverted+" fills / "+solidPieces+" pieces, retained="+solidRetained+", native gradients="+gradientRetained;''')
])
# Host-independent geometry tests exercise the hole, concavity, multiple
# islands, and triangle cases. Native integration remains a distinct gate.
edit("tests/Program.cs",[
('        TestDenseHatchRecovery();',
 '        TestDenseHatchRecovery();\n        TestSolidHatchStrips();'),
('    static void TestDenseHatchRecovery(){',r'''    static void TestSolidHatchStrips(){
        Func<double,double,List<StoredHatchPolicy.P>> ring=(a,b)=>new List<StoredHatchPolicy.P>{new StoredHatchPolicy.P(a,a),new StoredHatchPolicy.P(b,a),new StoredHatchPolicy.P(b,b),new StoredHatchPolicy.P(a,b)};
        var loops=new List<List<StoredHatchPolicy.P>>{ring(0,10),ring(2,8),ring(4,6)};
        var mesh=StoredHatchPolicy.SolidStrips(loops,100);
        Check(Math.Abs(mesh.Sum(s=>s.Area)-68)<1e-9,"solid fill nested hole and island area");
        Check(!mesh.Any(s=>s.A.Y<3&&s.C.Y>3&&s.A.X<3&&s.B.X>3),"solid fill hole not covered");
        var concave=new List<StoredHatchPolicy.P>{new StoredHatchPolicy.P(0,0),new StoredHatchPolicy.P(6,0),new StoredHatchPolicy.P(6,2),new StoredHatchPolicy.P(2,2),new StoredHatchPolicy.P(2,6),new StoredHatchPolicy.P(0,6)};
        Check(Math.Abs(StoredHatchPolicy.SolidStrips(new List<List<StoredHatchPolicy.P>>{concave},100).Sum(s=>s.Area)-20)<1e-9,"concave solid area");
        var triangle=new List<StoredHatchPolicy.P>{new StoredHatchPolicy.P(0,0),new StoredHatchPolicy.P(6,0),new StoredHatchPolicy.P(3,4)};
        Check(Math.Abs(StoredHatchPolicy.SolidStrips(new List<List<StoredHatchPolicy.P>>{triangle},100).Sum(s=>s.Area)-12)<1e-9,"triangle fill area");
        bool rejected=false;try{StoredHatchPolicy.SolidStrips(loops,1);}catch(InvalidDataException){rejected=true;}
        Check(rejected,"solid mesh budget prevents partial replacement");
    }
    static void TestDenseHatchRecovery(){''')
])
for file in ("BUILD_MSI.ps1","src/AP.Str.XClip.csproj","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.16.0" in s;p.write_text(s.replace("1.16.0","1.16.1"),encoding="utf-8")
print("Applied V1.16.1: isolated solid hatch boundary bypass with checked mesh areas, native gradient preservation and independent diagnostics.")
