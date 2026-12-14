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

write("src/StoredHatchPolicy.cs",r'''using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
namespace AP.Str.XClip {
internal static class StoredHatchPolicy {
    internal struct P {
        internal double X,Y;
        internal P(double x,double y){X=x;Y=y;}
        internal P Plus(P p)=>new P(X+p.X,Y+p.Y);
        internal P Minus(P p)=>new P(X-p.X,Y-p.Y);
        internal P Mul(double d)=>new P(X*d,Y*d);
        internal double Dot(P p)=>X*p.X+Y*p.Y;
        internal double Dist(P p){var v=Minus(p);return Math.Sqrt(v.Dot(v));}
    }
    internal sealed class Family {
        internal double Angle;internal P Base,Offset;internal double[] Dashes;
    }
    internal struct Stroke {
        internal P A,B;internal Stroke(P a,P b){A=a;B=b;}
    }
    static bool Finite(double d)=>!double.IsNaN(d)&&!double.IsInfinity(d);
    static double Num(string s){
        if(!double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out double d)||!Finite(d))throw new InvalidDataException("Invalid hatch DXF number.");
        return d;
    }
    static int Int(string s,int max){
        double d=Num(s);if(d<0||d>max||Math.Floor(d)!=d)throw new InvalidDataException("Invalid hatch DXF count.");return (int)d;
    }
    internal static Dictionary<string,List<Family>> ReadDxf(TextReader input,ISet<string> wanted){
        var result=new Dictionary<string,List<Family>>(StringComparer.OrdinalIgnoreCase);
        var fields=new List<KeyValuePair<int,string>>();
        string handle=null;bool hatch=false;
        Action finish=()=>{
            if(!hatch||handle==null||!wanted.Contains(handle))return;
            try{
                int i=fields.FindIndex(x=>x.Key==78);if(i<0)throw new InvalidDataException("Missing pattern definitions.");
                int n=Int(fields[i++].Value,4096);
                Func<int,double> read=code=>{
                    if(i>=fields.Count||fields[i].Key!=code)throw new InvalidDataException("Unexpected hatch DXF group; expected "+code);
                    return Num(fields[i++].Value);
                };
                var list=new List<Family>();
                for(int j=0;j<n;j++){
                    var f=new Family{Angle=read(53)*Math.PI/180,Base=new P(read(43),read(44)),Offset=new P(read(45),read(46))};
                    double rawCount=read(79);int count=(int)rawCount;
                    if(rawCount<0||rawCount>4096||rawCount!=count)throw new InvalidDataException("Invalid dash count.");
                    f.Dashes=new double[count];for(int k=0;k<count;k++)f.Dashes[k]=read(49);
                    list.Add(f);
                }
                if(list.Count>0)result[handle]=list;
            }catch(InvalidDataException){}
        };
        string line,value;
        while((line=input.ReadLine())!=null){
            value=input.ReadLine();if(value==null)throw new InvalidDataException("Truncated DXF.");
            if(!int.TryParse(line.Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int code))throw new InvalidDataException("Invalid DXF group code.");
            if(code==0){finish();hatch=value.Trim().Equals("HATCH",StringComparison.OrdinalIgnoreCase);handle=null;fields.Clear();continue;}
            if(!hatch)continue;
            if(code==5)handle=value.Trim();
            if(handle!=null&&wanted.Contains(handle)){
                if(fields.Count>=250000)throw new InvalidDataException("Hatch DXF field limit.");
                fields.Add(new KeyValuePair<int,string>(code,value.Trim()));
            }
        }
        finish();return result;
    }
    internal static double Area(List<P> ring){
        var origin=ring[0];double sum=0;
        for(int i=1;i+1<ring.Count;i++){var a=ring[i].Minus(origin);var b=ring[i+1].Minus(origin);sum+=a.X*b.Y-a.Y*b.X;}
        return Math.Abs(sum)*.5;
    }
    internal static bool Inside(P p,List<P> ring){
        bool inside=false;
        for(int i=0,j=ring.Count-1;i<ring.Count;j=i++){
            var a=ring[j];var b=ring[i];
            if((a.Y>p.Y)!=(b.Y>p.Y)&&p.X<(b.X-a.X)*(p.Y-a.Y)/(b.Y-a.Y)+a.X)inside=!inside;
        }
        return inside;
    }
    internal static double ParityArea(List<List<P>> loops){
        double area=0;
        for(int i=0;i<loops.Count;i++){
            int depth=0;for(int j=0;j<loops.Count;j++)if(i!=j&&Inside(loops[i][0],loops[j]))depth++;
            area+=(depth%2==0?1:-1)*Area(loops[i]);
        }
        return area;
    }
    internal static List<Stroke> Render(List<List<P>> loops,List<Family> families,int limit){
        if(loops.Count==0||loops.Any(l=>l.Count<3)||families.Count==0||limit<1)throw new InvalidDataException("Empty hatch geometry.");
        var result=new List<Stroke>();long work=0;
        var vertices=loops.SelectMany(l=>l).ToArray();
        if(vertices.Length>20000)throw new InvalidDataException("Boundary complexity limit.");
        var origin=vertices[0];
        foreach(var family in families){
            var u=new P(Math.Cos(family.Angle),Math.Sin(family.Angle));var v=new P(-u.Y,u.X);
            var baseLocal=family.Base.Minus(origin);
            var projected=loops.Select(l=>l.Select(p=>{var q=p.Minus(origin);return new P(q.Dot(u),q.Dot(v));}).ToArray()).ToArray();
            double by=baseLocal.Dot(v),bx=baseLocal.Dot(u),step=family.Offset.Dot(v),shift=family.Offset.Dot(u);
            if(Math.Abs(step)<1e-10||!Finite(step))throw new InvalidDataException("Invalid pattern row spacing.");
            double low=projected.Min(l=>l.Min(p=>p.Y)),high=projected.Max(l=>l.Max(p=>p.Y));
            double k0=(low-by)/step,k1=(high-by)/step;
            double first=Math.Ceiling(Math.Min(k0,k1)-1e-9),last=Math.Floor(Math.Max(k0,k1)+1e-9);
            if(!Finite(first)||!Finite(last)||Math.Abs(first)>1e12||Math.Abs(last)>1e12||last-first>limit)throw new InvalidDataException("Pattern row budget.");
            double period=family.Dashes.Sum(d=>Math.Abs(d));
            if(family.Dashes.Length>0&&period<1e-10)throw new InvalidDataException("Invalid dash period.");
            for(long k=(long)first;k<=(long)last;k++){
                if((work+=vertices.Length)>30000000)throw new InvalidDataException("Pattern intersection budget.");
                double y=by+k*step,phase=bx+k*shift;
                var cuts=new List<double>();
                foreach(var loop in projected)for(int i=0,j=loop.Length-1;i<loop.Length;j=i++){
                    var a=loop[j];var b=loop[i];
                    // Half-open crossings avoid double counting vertices and tangencies.
                    if((a.Y>y)!=(b.Y>y))cuts.Add(a.X+(y-a.Y)*(b.X-a.X)/(b.Y-a.Y));
                }
                cuts.Sort();if(cuts.Count%2!=0)throw new InvalidDataException("Open hatch scanline.");
                Action<double,double> add=(a,b)=>{
                    if(result.Count>=limit)throw new InvalidDataException("Pattern stroke budget.");
                    var p=origin.Plus(u.Mul(a)).Plus(v.Mul(y));var q=origin.Plus(u.Mul(b)).Plus(v.Mul(y));
                    if(!Finite(p.X)||!Finite(p.Y)||!Finite(q.X)||!Finite(q.Y))throw new InvalidDataException("Nonfinite pattern stroke.");
                    result.Add(new Stroke(p,q));
                };
                for(int i=0;i<cuts.Count;i+=2){
                    double a=cuts[i],b=cuts[i+1];if(b-a<1e-10)continue;
                    if(family.Dashes.Length==0){add(a,b);continue;}
                    double start=Math.Floor((a-phase)/period),end=Math.Floor((b-phase)/period);
                    if(!Finite(start)||!Finite(end)||Math.Abs(start)>1e12||Math.Abs(end)>1e12||end-start>limit)throw new InvalidDataException("Dash repetition budget.");
                    for(long j=(long)start;j<=(long)end;j++){
                        double x=phase+j*period;
                        foreach(double d in family.Dashes){
                            if(++work>30000000)throw new InvalidDataException("Pattern dash budget.");
                            double next=x+Math.Abs(d);
                            if(d==0){if(x>=a&&x<b)add(x,x);}
                            else if(d>0){double left=Math.Max(a,x),right=Math.Min(b,next);if(right-left>1e-10)add(left,right);}
                            x=next;
                        }
                    }
                }
            }
        }
        if(result.Count==0)throw new InvalidDataException("No finite pattern strokes inside boundary.");
        return result;
    }
}
}
''')
write("src/StoredHatchFallback.cs",r'''using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using P=AP.Str.XClip.StoredHatchPolicy.P;
namespace AP.Str.XClip {
internal static class StoredHatchFallback {
    internal static Dictionary<string,List<StoredHatchPolicy.Family>> Read(Database db,ISet<string> wanted){
        string path=Path.Combine(Path.GetTempPath(),"APX_HATCH_"+Guid.NewGuid().ToString("N")+".dxf");
        try{db.DxfOut(path,16,DwgVersion.Current);using(var reader=new StreamReader(path))return StoredHatchPolicy.ReadDxf(reader,wanted);}
        finally{try{File.Delete(path);}catch(System.Exception){}}
    }
    static P Pt(Point2d p)=>new P(p.X,p.Y);
    static void Arc(List<P> points,P center,double radius,double angle,double sweep,double tol){
        if(radius<=0||double.IsNaN(radius)||double.IsInfinity(radius)||Math.Abs(sweep)<1e-12)throw new InvalidDataException("Invalid hatch arc.");
        double step=2*Math.Acos(Math.Max(-1,Math.Min(1,1-tol/radius)));
        if(step<1e-8)throw new InvalidDataException("Arc tolerance exceeds precision.");
        int n=Math.Max(1,(int)Math.Ceiling(Math.Abs(sweep)/Math.Min(step,Math.PI/8)));
        if(n>20000||points.Count+n>20000)throw new InvalidDataException("Arc tessellation budget.");
        for(int i=1;i<=n;i++){double a=angle+sweep*i/n;points.Add(new P(center.X+radius*Math.Cos(a),center.Y+radius*Math.Sin(a)));}
    }
    static void Bulge(List<P> points,P a,P b,double bulge,double tol){
        double length=a.Dist(b);if(length<1e-10)return;
        if(Math.Abs(bulge)<1e-12){points.Add(b);return;}
        var d=b.Minus(a);var mid=a.Plus(b).Mul(.5);double offset=length*(1-bulge*bulge)/(4*bulge);
        var c=mid.Plus(new P(-d.Y/length,d.X/length).Mul(offset));
        Arc(points,c,c.Dist(a),Math.Atan2(a.Y-c.Y,a.X-c.X),4*Math.Atan(bulge),tol);
        points[points.Count-1]=b;
    }
    static List<List<P>> Loops(Hatch h,double tol){
        var loops=new List<List<P>>();double join=Math.Max(1e-7,tol*.1);
        for(int i=0;i<h.NumberOfLoops;i++){
            var loop=h.GetLoopAt(i);var points=new List<P>();
            if(loop.IsPolyline){
                var vertexList=new List<BulgeVertex>();foreach(BulgeVertex vertex in loop.Polyline)vertexList.Add(vertex);var vertices=vertexList.ToArray();
                if(vertices.Length<2)throw new InvalidDataException("Invalid polyline loop.");
                points.Add(Pt(vertices[0].Vertex));
                for(int j=0;j<vertices.Length;j++)Bulge(points,Pt(vertices[j].Vertex),Pt(vertices[(j+1)%vertices.Length].Vertex),vertices[j].Bulge,tol);
            }else{
                foreach(Curve2d curve in loop.Curves){
                    P a,b;
                    if(curve is LineSegment2d line){a=Pt(line.StartPoint);b=Pt(line.EndPoint);}
                    else if(curve is CircularArc2d arc){a=Pt(arc.StartPoint);b=Pt(arc.EndPoint);}
                    else throw new InvalidDataException("Unsupported hatch boundary edge: "+curve.GetType().Name);
                    if(points.Count==0)points.Add(a);
                    else if(points[points.Count-1].Dist(a)>join)throw new InvalidDataException("Open hatch edge loop.");
                    if(curve is CircularArc2d ca){
                        var c=Pt(ca.Center);double start=Math.Atan2(a.Y-c.Y,a.X-c.X),end=Math.Atan2(b.Y-c.Y,b.X-c.X),sweep=end-start;
                        if(ca.IsClockWise){while(sweep>=0)sweep-=2*Math.PI;}else{while(sweep<=0)sweep+=2*Math.PI;}
                        if(a.Dist(b)<join)sweep=ca.IsClockWise?-2*Math.PI:2*Math.PI;
                        Arc(points,c,ca.Radius,start,sweep,tol);points[points.Count-1]=b;
                    }else points.Add(b);
                }
            }
            if(points.Count<4||points[0].Dist(points[points.Count-1])>join)throw new InvalidDataException("Unclosed hatch loop.");
            points.RemoveAt(points.Count-1);
            if(points.Count<3||StoredHatchPolicy.Area(points)<=0)throw new InvalidDataException("Degenerate hatch loop.");
            loops.Add(points);
        }
        return loops;
    }
    internal static List<Entity> Render(Hatch h,List<StoredHatchPolicy.Family> families,double mm,double scale,int limit){
        if(h.HatchStyle!=HatchStyle.Normal||Math.Abs(h.Normal.X)>1e-8||Math.Abs(h.Normal.Y)>1e-8||h.Normal.Z<=0)
            throw new InvalidDataException("Stored-pattern recovery supports planar XY normal-island hatches only.");
        double tol=.005/(mm*scale);
        var loops=Loops(h,tol);
        double nativeArea=h.Area,approx=StoredHatchPolicy.ParityArea(loops);
        if(nativeArea<=0||Math.Abs(approx-nativeArea)>Math.Max(nativeArea*.0005,tol*tol*4))throw new InvalidDataException("Boundary area verification failed.");
        var strokes=StoredHatchPolicy.Render(loops,families,limit);
        var output=new List<Entity>();
        try{
            foreach(var s in strokes){
                var a=new Point3d(s.A.X,s.A.Y,h.Elevation);var b=new Point3d(s.B.X,s.B.Y,h.Elevation);
                Entity e=a.DistanceTo(b)<1e-10?(Entity)new DBPoint(a):new Line(a,b);
                output.Add(e);e.SetPropertiesFrom(h);
            }
            return output;
        }catch{foreach(var e in output)e.Dispose();throw;}
    }
}
}
''')

p=root/"src/RevitHatchFidelity.cs";s=p.read_text(encoding="utf-8-sig")
def rep(a,b):
    global s
    assert s.count(a)==1,(a[:130],s.count(a))
    s=s.replace(a,b,1)
rep('internal int Converted,Strokes,Preserved,Unconverted,DotGlyphs,ExistingPoints,SmallGlyphs;','internal int Converted,Strokes,Preserved,Unconverted,DotGlyphs,ExistingPoints,SmallGlyphs,StoredRecovered;')
rep('+" vector strokes, "+DotGlyphs','+" vector strokes ("+StoredRecovered+" stored-pattern recoveries), "+DotGlyphs')
rep('        double mm=HatchDotPolicy.MillimetersPerUnit((int)db.Insunits);\n        foreach(var id in ids){',r'''        double mm=HatchDotPolicy.MillimetersPerUnit((int)db.Insunits);
        var retry=new List<ObjectId>();var reasons=new Dictionary<ObjectId,string>();
        Dictionary<string,List<StoredHatchPolicy.Family>> stored=null;
        for(int pass=0;pass<2;pass++){
        if(pass==1){
            if(retry.Count==0)break;
            try{stored=StoredHatchFallback.Read(db,new HashSet<string>(retry.Select(id=>id.Handle.ToString()),StringComparer.OrdinalIgnoreCase));}
            catch(System.Exception ex){stored=new Dictionary<string,List<StoredHatchPolicy.Family>>();report.Notes.Add("Stored pattern DXF extraction failed: "+ex.Message);}
        }
        foreach(var id in (pass==0?ids:retry)){''')
rep('var h=(Hatch)tr.GetObject(id,OpenMode.ForRead);','var h=(Hatch)tr.GetObject(id,OpenMode.ForWrite,false,true);')
# Leave intentional fills untouched. Background-colored patterned hatches
# still remain as a separate explicitly unconverted case, not a silent pass.
rep('if(string.Equals(h.PatternName,"SOLID",StringComparison.OrdinalIgnoreCase)||h.IsGradient||!h.BackgroundColor.IsNone){','if(string.Equals(h.PatternName,"SOLID",StringComparison.OrdinalIgnoreCase)||h.IsGradient){')
rep('                    if(report.Strokes>=Total)throw new InvalidOperationException("Total vector budget reached.");',
'''                    if(!h.BackgroundColor.IsNone)throw new InvalidOperationException("Explicit pattern background requires preserving composite fill.");
                    if(report.Strokes>=Total)throw new InvalidOperationException("Total vector budget reached.");''')
rep('                    var errors=new List<string>();','''                    var errors=new List<string>();
                    if(pass==1){
                        if(!stored.TryGetValue(id.Handle.ToString(),out var families))throw new InvalidOperationException("Stored pattern definition unavailable.");
                        strokes=StoredHatchFallback.Render(h,families,mm,scales[h.OwnerId],Math.Min(PerHatch,Total-report.Strokes));
                    }else{''')
rep('                    if(strokes==null||strokes.Count==0)throw new InvalidOperationException("No native pattern strokes: "+string.Join(" | ",errors));','''                    }
                    if(strokes==null||strokes.Count==0)throw new InvalidOperationException("No native pattern strokes: "+string.Join(" | ",errors));''')
rep('report.Converted++;report.Strokes+=strokes.Count;','report.Converted++;if(pass==1)report.StoredRecovered++;report.Strokes+=strokes.Count;')
rep('''                report.Unconverted++;
                if(report.Notes.Count<40)report.Notes.Add("Hatch "+label+" retained: "+ex.Message);''','''                if(pass==0){retry.Add(id);reasons[id]=ex.Message;}
                else{
                    report.Unconverted++;
                    if(report.Notes.Count<200)report.Notes.Add("Hatch "+label+" retained: native="+reasons[id]+"; stored="+ex.Message);
                }''')
rep('        // XCLIP may have already exploded','        }\n        // XCLIP may have already exploded')
p.write_text(s,encoding="utf-8")

edit("src/RevitPack.cs",[
('new XAttribute("hatchConverted",hatchReport.Converted),','new XAttribute("hatchEngine","1.15.6"),new XAttribute("hatchStoredRecovered",hatchReport.StoredRecovered),new XAttribute("hatchConverted",hatchReport.Converted),'),
('new XElement("layers",layerRows),rows)','new XElement("layers",layerRows),new XElement("hatchDiagnostics",hatchReport.Notes.Select(note=>new XElement("note",note))),rows)'),
('return "Pack performance:',r'return (hatchReport.Unconverted>0||hatchReport.SmallGlyphs>0?"WARNING: Hatch fidelity incomplete; "+hatchReport.Unconverted+" retained item(s), "+hatchReport.SmallGlyphs+" density-limited glyph(s). See F2.\n":"")+"Pack performance:')
])
edit("src/ReleaseDiagnostics.cs",[
('var timing=System.Linq.Enumerable.FirstOrDefault(lines,l=>l.StartsWith("Pack performance:",StringComparison.Ordinal));','var timing=System.Linq.Enumerable.FirstOrDefault(lines,l=>l.StartsWith("Pack performance:",StringComparison.Ordinal));\n            var hatchWarning=System.Linq.Enumerable.FirstOrDefault(lines,l=>l.StartsWith("WARNING: Hatch fidelity incomplete",StringComparison.Ordinal));'),
('+(timing==null?"":"\\n"+timing)+"\\nFull diagnostics: F2.";','+(timing==null?"":"\\n"+timing)+(hatchWarning==null?"":"\\n"+hatchWarning)+"\\nFull diagnostics: F2.";')
])
# Report the exact geometry pack used by Revit. An old or incomplete
# pack must never be mistaken for a verified V1.15.6 hatch recovery.
edit("revit/SmartImport.cs",[
('sealed class Pack {internal string Geometry,GeometryHash,Layer,Units;','sealed class Pack {internal string Geometry,GeometryHash,Layer,Units,HatchStatus;'),
('var p=new Pack{Units=Attr(root,"units"),Layer=Attr(root,"controlLayer"),X=Num(root,"controlX"),Y=Num(root,"controlY"),L=Num(root,"controlLength")};',
'''var p=new Pack{Units=Attr(root,"units"),Layer=Attr(root,"controlLayer"),X=Num(root,"controlX"),Y=Num(root,"controlY"),L=Num(root,"controlLength")};
        var hatchEngine=(string)root.Attribute("hatchEngine");
        if(hatchEngine==null)p.HatchStatus="Hatch: older pack; use Update pack in AutoCAD for current hatch recovery.";
        else{
            int converted=(int?)root.Attribute("hatchConverted")??0,stored=(int?)root.Attribute("hatchStoredRecovered")??0;
            int retained=(int?)root.Attribute("hatchUnconverted")??0,small=(int?)root.Attribute("smallDotGlyphs")??0;
            p.HatchStatus="Hatch engine "+hatchEngine+": converted="+converted+", stored recovery="+stored+", retained="+retained+", small glyphs="+small;
            if(retained>0||small>0)p.HatchStatus+=". WARNING: hatch fidelity not fully verified.";
        }'''),
(r'+"\nImages embedded in RVT: "+images.Count',r'+"\n"+p.HatchStatus+"\nImages embedded in RVT: "+images.Count')
])
# The base host-independent test harness does not import collections.
p=root/"tests/Program.cs";s=p.read_text(encoding="utf-8-sig")
if "using System.Collections.Generic;" not in s:s="using System.Collections.Generic;\n"+s
p.write_text(s,encoding="utf-8")
edit("tests/DepthRegression.csproj",[
('<Compile Include="../src/ReplayCase.cs" Link="ReplayCase.cs"/>','<Compile Include="../src/ReplayCase.cs" Link="ReplayCase.cs"/><Compile Include="../src/StoredHatchPolicy.cs" Link="StoredHatchPolicy.cs"/>')
])
edit("tests/Program.cs",[
('        TestImportPreferences();',r'''        TestImportPreferences();
        TestStoredHatchRecovery();'''),
('    static void TestImportPreferences()',r'''    static void TestStoredHatchRecovery(){
        var outer=new List<StoredHatchPolicy.P>{new StoredHatchPolicy.P(0,0),new StoredHatchPolicy.P(10,0),new StoredHatchPolicy.P(10,10),new StoredHatchPolicy.P(0,10)};
        var hole=new List<StoredHatchPolicy.P>{new StoredHatchPolicy.P(3,3),new StoredHatchPolicy.P(7,3),new StoredHatchPolicy.P(7,7),new StoredHatchPolicy.P(3,7)};
        var loops=new List<List<StoredHatchPolicy.P>>{outer,hole};
        Check(Math.Abs(StoredHatchPolicy.ParityArea(loops)-84)<1e-9,"stored hatch island area");
        string dxf="0\nHATCH\n5\nABC\n78\n1\n53\n0\n43\n0\n44\n1\n45\n0\n46\n2\n79\n0\n0\nEOF\n";
        var patterns=StoredHatchPolicy.ReadDxf(new StringReader(dxf),new HashSet<string>{"ABC"});
        Check(patterns.Count==1&&patterns["ABC"].Count==1,"stored DXF pattern read");
        var strokes=StoredHatchPolicy.Render(loops,patterns["ABC"],1000);
        Check(strokes.Any(s=>Math.Abs(s.A.Y-5)<1e-9&&Math.Abs(s.A.X)<1e-9&&Math.Abs(s.B.X-3)<1e-9)&&
              strokes.Any(s=>Math.Abs(s.A.Y-5)<1e-9&&Math.Abs(s.A.X-7)<1e-9&&Math.Abs(s.B.X-10)<1e-9),"stored hatch clips around hole");
        Check(!strokes.Any(s=>s.A.Y>3&&s.A.Y<7&&s.A.X<7&&s.B.X>3),"no stroke crosses island");
        patterns["ABC"][0].Dashes=new[]{0.0,-2.0};
        var dots=StoredHatchPolicy.Render(loops,patterns["ABC"],1000);
        Check(dots.Count>0&&dots.All(s=>s.A.Dist(s.B)<1e-9),"stored dot pattern preserved");
        bool rejected=false;
        try{StoredHatchPolicy.Render(loops,patterns["ABC"],1);}catch(InvalidDataException){rejected=true;}
        Check(rejected,"stored hatch budget enforced");
    }
    static void TestImportPreferences()''')
])

# Guard against the V1.15.3 short-line-to-SOLID expansion. Native points
# still use the established glyph path; finite dashes retain exact geometry.
edit("src/HatchDotPolicy.cs",[
    ('    internal static double Target(double mmPerUnit,double minScale){',
     '''    internal static bool IsPointLike(double length){
        if(double.IsNaN(length)||double.IsInfinity(length)||length<0)
            throw new ArgumentException("Invalid native hatch stroke length.");
        return length<=1e-9;
    }
    internal static double Target(double mmPerUnit,double minScale){''')
])
edit("src/RevitDotGlyphs.cs",[
    ('if(e is Line line)return line.Length<target*.5;',
     'if(e is Line line)return HatchDotPolicy.IsPointLike(line.Length);')
])
edit("src/RevitHatchFidelity.cs",[
    ('SmallGlyphs,StoredRecovered;', 'SmallGlyphs,StoredRecovered,ShortLinesRetained;'),
    ('+" density-limited small glyph(s); "+Preserved',
     '+" density-limited small glyph(s); "+ShortLinesRetained+" finite short line(s) retained; "+Preserved'),
    ('double scale=scales[h.OwnerId],target=HatchDotPolicy.Target(mm,scale);',
     '''double scale=scales[h.OwnerId],target=HatchDotPolicy.Target(mm,scale);
                    int shortLines=strokes.OfType<Line>().Count(l=>!HatchDotPolicy.IsPointLike(l.Length)&&l.Length<target*.5);'''),
    ('report.Converted++;if(pass==1)report.StoredRecovered++;report.Strokes+=strokes.Count;',
     'report.Converted++;if(pass==1)report.StoredRecovered++;report.ShortLinesRetained+=shortLines;report.Strokes+=strokes.Count;'),
    ('        if(report.SmallGlyphs>0&&report.Notes.Count<40)',
     '''        if(report.ShortLinesRetained>0&&report.Notes.Count<200)report.Notes.Add("Finite short strokes retained as lines; Revit display of sub-tolerance curves requires runtime verification.");
        if(report.SmallGlyphs>0&&report.Notes.Count<40)''')
])
edit("src/RevitPack.cs",[
    ('new XAttribute("hatchDotGlyphs",hatchReport.DotGlyphs),',
     'new XAttribute("hatchDotGlyphs",hatchReport.DotGlyphs),new XAttribute("hatchShortLinesRetained",hatchReport.ShortLinesRetained),'),
    ('hatchReport.Unconverted>0||hatchReport.SmallGlyphs>0?',
     'hatchReport.Unconverted>0||hatchReport.SmallGlyphs>0||hatchReport.ShortLinesRetained>0?'),
    ('+" density-limited glyph(s). See F2.', '+" density-limited glyph(s), "+hatchReport.ShortLinesRetained+" finite short line(s) require display verification. See F2.')
])
edit("revit/SmartImport.cs",[
    ('small=(int?)root.Attribute("smallDotGlyphs")??0;',
     'small=(int?)root.Attribute("smallDotGlyphs")??0,shortLines=(int?)root.Attribute("hatchShortLinesRetained")??0;'),
    ('+", small glyphs="+small;', '+", small glyphs="+small+", finite short lines="+shortLines;'),
    ('if(retained>0||small>0)p.HatchStatus', 'if(retained>0||small>0||shortLines>0)p.HatchStatus')
])
edit("tests/Program.cs",[
    ('        TestStoredHatchRecovery();',
     '''        TestStoredHatchRecovery();
        Check(HatchDotPolicy.IsPointLike(0),"true hatch point");
        Check(!HatchDotPolicy.IsPointLike(.00001),"finite tiny hatch line retained");
        Check(!HatchDotPolicy.IsPointLike(.5),"short hatch dash must not become SOLID");
        Check(!HatchDotPolicy.IsPointLike(2),"normal hatch line retained");''')
])
edit("src/RevitHatchNativeTest.cs",[
    ('                var report=RevitHatchFidelity.Apply(db,modelId);',
     '''                using(var shortStroke=new Line(new Point3d(0,0,0),new Point3d(.5,0,0)))
                using(var nativeDot=new DBPoint(new Point3d(0,0,0)))
                using(var zeroStroke=new Line(new Point3d(0,0,0),new Point3d(0,0,0))){
                    if(RevitDotGlyphs.NeedsGlyph(shortStroke,1.6)||!RevitDotGlyphs.NeedsGlyph(nativeDot,1.6)||!RevitDotGlyphs.NeedsGlyph(zeroStroke,1.6))
                        throw new InvalidOperationException("Hatch finite stroke/dot classification regression.");
                }
                var report=RevitHatchFidelity.Apply(db,modelId);''')
])

for file in ("BUILD_MSI.ps1","src/AP.Str.XClip.csproj","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.15.5" in s;p.write_text(s.replace("1.15.5","1.15.6"),encoding="utf-8")
print("Applied V1.15.6: bounded stored-pattern fallback, forced write on copied locked layers, persistent hatch audit and visible incomplete warnings.")
