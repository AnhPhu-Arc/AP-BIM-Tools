"""V1.15.8: density-safe hatch vectors and verified island/OCS recovery.
Apply after V1.15.7. No changes to source DWG, attribute, OLE or UI engines.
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
p=root/"src/HatchDotPolicy.cs";s=p.read_text(encoding="utf-8-sig")
a=s.index("    // Uniform grid, bounded lookups.")
b=s.rfind("\n}\n}")
assert b>a
s=s[:a]+r'''    // Balanced 2-D KD tree; no arbitrary per-cell density cutoff.
    // Collapse coincident centers for search only. All source entities remain.
    internal sealed class Neighbors {
        sealed class Node {
            internal double X,Y;
            internal Node Left,Right;
        }
        readonly double radius;
        readonly HashSet<Tuple<double,double>> unique=new HashSet<Tuple<double,double>>();
        Node root;bool dirty=true;
        internal Neighbors(double target){
            radius=target/.30;
            if(double.IsNaN(radius)||double.IsInfinity(radius)||radius<=0)throw new ArgumentException("Invalid dot search radius.");
        }
        static bool Finite(double x)=>!double.IsNaN(x)&&!double.IsInfinity(x);
        internal void Add(double x,double y){
            if(!Finite(x)||!Finite(y))throw new ArgumentException("Nonfinite dot coordinate.");
            if(unique.Add(Tuple.Create(x,y)))dirty=true;
            if(unique.Count>750000)throw new InvalidOperationException("Total dot search budget exceeded.");
        }
        static Node Build(Tuple<double,double>[] a,int lo,int hi,int depth){
            if(lo>=hi)return null;
            bool x=(depth&1)==0;
            Array.Sort(a,lo,hi-lo,Comparer<Tuple<double,double>>.Create((u,v)=>{
                int c=(x?u.Item1.CompareTo(v.Item1):u.Item2.CompareTo(v.Item2));
                return c!=0?c:(x?u.Item2.CompareTo(v.Item2):u.Item1.CompareTo(v.Item1));
            }));
            int mid=lo+(hi-lo)/2;var p=a[mid];
            return new Node{X=p.Item1,Y=p.Item2,Left=Build(a,lo,mid,depth+1),Right=Build(a,mid+1,hi,depth+1)};
        }
        static void Search(Node n,double x,double y,int depth,ref double best){
            if(n==null)return;
            double dx=x-n.X,dy=y-n.Y,d=Math.Sqrt(dx*dx+dy*dy);
            // Exact duplicate centers are not distinct neighbors. Do not
            // ignore a real close center merely because a block is tiny.
            if(d>0&&d<best)best=d;
            double split=(depth&1)==0?dx:dy;
            var first=split<0?n.Left:n.Right;var other=split<0?n.Right:n.Left;
            Search(first,x,y,depth+1,ref best);
            if(Math.Abs(split)<best)Search(other,x,y,depth+1,ref best);
        }
        internal double Nearest(double x,double y){
            if(!Finite(x)||!Finite(y))throw new ArgumentException("Nonfinite dot query.");
            if(dirty){var a=new Tuple<double,double>[unique.Count];unique.CopyTo(a);root=Build(a,0,a.Length,0);dirty=false;}
            double best=radius;Search(root,x,y,0,ref best);return best;
        }
    }'''+s[b:]
p.write_text(s,encoding="utf-8")

# Preserve actual AutoCAD island style instead of treating all hatches as
# Normal. Area validation in StoredHatchFallback remains mandatory.
edit("src/StoredHatchPolicy.cs",[
('    internal static double ParityArea(List<List<P>> loops){',r'''    internal static List<List<P>> SelectIslandLoops(List<List<P>> loops,int style){
        if(style==0)return loops;
        if(style!=1&&style!=2)throw new InvalidDataException("Unsupported hatch island style.");
        var result=new List<List<P>>();
        for(int i=0;i<loops.Count;i++){
            int depth=0;
            for(int j=0;j<loops.Count;j++)if(i!=j&&Inside(loops[i][0],loops[j]))depth++;
            if(depth<=(style==1?1:0))result.Add(loops[i]);
        }
        if(result.Count==0)throw new InvalidDataException("No outer hatch boundaries.");
        return result;
    }
    internal static double ParityArea(List<List<P>> loops){''')
])
edit("src/StoredHatchFallback.cs",[
('''        if(h.HatchStyle!=HatchStyle.Normal||Math.Abs(h.Normal.X)>1e-8||Math.Abs(h.Normal.Y)>1e-8||h.Normal.Z<=0)
            throw new InvalidDataException("Stored-pattern recovery supports planar XY normal-island hatches only.");
        double tol=.005/(mm*scale);
        var loops=Loops(h,tol);''',
'''        if(Math.Abs(h.Normal.X)>1e-8||Math.Abs(h.Normal.Y)>1e-8||Math.Abs(h.Normal.Z)<1e-8)
            throw new InvalidDataException("Stored-pattern recovery supports XY planes, including reversed normals; normal="+h.Normal);
        int style=h.HatchStyle==HatchStyle.Normal?0:h.HatchStyle==HatchStyle.Outer?1:h.HatchStyle==HatchStyle.Ignore?2:-1;
        double tol=.005/(mm*scale);
        var loops=StoredHatchPolicy.SelectIslandLoops(Loops(h,tol),style);
        var ocsToWcs=Matrix3d.PlaneToWorld(h.Normal);'''),
('var a=new Point3d(s.A.X,s.A.Y,h.Elevation);var b=new Point3d(s.B.X,s.B.Y,h.Elevation);',
 'var a=new Point3d(s.A.X,s.A.Y,h.Elevation).TransformBy(ocsToWcs);var b=new Point3d(s.B.X,s.B.Y,h.Elevation).TransformBy(ocsToWcs);')
])
edit("src/RevitHatchFidelity.cs",[
('if(dotStrokes.Length>0&&(Math.Abs(h.Normal.X)>1e-8||Math.Abs(h.Normal.Y)>1e-8||h.Normal.Z<=0))',
 'if(dotStrokes.Length>0&&(Math.Abs(h.Normal.X)>1e-8||Math.Abs(h.Normal.Y)>1e-8||Math.Abs(h.Normal.Z)<1e-8))'),
# Every pattern records native/fallback route, finite line count, dot count
# and physical size warnings. Preserve existing dot diameter cap; no merging.
('var appended=new ObjectIdCollection();\n                    foreach(var stroke in strokes){',
 '''var appended=new ObjectIdCollection();
                    double minDotMm=double.PositiveInfinity,maxDotMm=0;
                    foreach(var stroke in strokes){'''),
('if(diameter*mm*scale<1.2)small++;\n                            output=RevitDotGlyphs.Make(stroke,diameter);',
 '''double physical=diameter*mm*scale;
                            minDotMm=Math.Min(minDotMm,physical);maxDotMm=Math.Max(maxDotMm,physical);
                            if(physical<1.2)small++;
                            output=RevitDotGlyphs.Make(stroke,diameter);'''),
('report.Converted++;if(pass==1)report.StoredRecovered++;report.ShortLinesRetained+=shortLines;report.Strokes+=strokes.Count;report.DotGlyphs+=glyphs.Count;report.SmallGlyphs+=small;',
 '''report.Converted++;if(pass==1)report.StoredRecovered++;report.ShortLinesRetained+=shortLines;report.Strokes+=strokes.Count;report.DotGlyphs+=glyphs.Count;report.SmallGlyphs+=small;
                    if(report.Notes.Count<200)report.Notes.Add("Pattern "+label+": route="+(pass==1?"stored":"native")+"; strokes="+strokes.Count+"; finite lines="+(strokes.Count-glyphs.Count)+"; dots="+glyphs.Count+"; small="+small+"; shortLines="+shortLines+"; minDotMm="+(glyphs.Count==0?"n/a":minDotMm.ToString("R",System.Globalization.CultureInfo.InvariantCulture))+"; maxDotMm="+maxDotMm.ToString("R",System.Globalization.CultureInfo.InvariantCulture));''')
])
# Audit includes the missing boundary and pattern definition metrics, not
# just the name and count. Useful on geometry.dwg if visual QA fails.
edit("src/HatchAuditCommand.cs",[
('+" | loops="+h.NumberOfLoops);',
 '''+" | loops="+h.NumberOfLoops+" | style="+h.HatchStyle+" | normal="+h.Normal+" | elevation="+h.Elevation+" | origin="+h.Origin+" | patternDefinitions="+h.NumberOfPatternDefinitions+" | color="+h.Color+" | lineweight="+h.LineWeight);''')
])
edit("src/RevitPack.cs",[
('new XAttribute("hatchEngine","1.15.7")','new XAttribute("hatchEngine","1.15.8")')
])
# Portable regressions: >2048 points in the former single cell, duplicate
# centers, closest-neighbor correctness, Normal/Outer/Ignore island areas.
edit("tests/Program.cs",[
('        TestStoredHatchRecovery();',
 r'''        TestStoredHatchRecovery();
        TestDenseHatchRecovery();'''),
('    static void TestStoredHatchRecovery(){',
 r'''    static void TestDenseHatchRecovery(){
        var grid=new HatchDotPolicy.Neighbors(1.6);
        for(int y=0;y<80;y++)for(int x=0;x<80;x++)grid.Add(x*.01,y*.01);
        for(int i=0;i<4000;i++)grid.Add(.4,.4);
        Check(Math.Abs(grid.Nearest(.4,.4)-.01)<1e-9,"6400 dense dots plus duplicates preserve nearest spacing");
        Check(Math.Abs(HatchDotPolicy.Diameter(1.6,grid.Nearest(.4,.4))-.003)<1e-9,"dense dots do not merge");
        var close=new HatchDotPolicy.Neighbors(1.6);
        close.Add(0,0);close.Add(1e-10,0);
        Check(Math.Abs(close.Nearest(0,0)-1e-10)<1e-14,"very close distinct dots are not duplicates");
        var rng=new Random(581);var search=new HatchDotPolicy.Neighbors(1.6);
        var points=new List<Tuple<double,double>>();
        for(int i=0;i<1000;i++){
            var p=Tuple.Create(rng.NextDouble()*30-15,rng.NextDouble()*30-15);
            points.Add(p);search.Add(p.Item1,p.Item2);
        }
        foreach(var p in points.Take(80)){
            double expected=1.6/.30;
            foreach(var q in points){
                double dx=p.Item1-q.Item1,dy=p.Item2-q.Item2,d=Math.Sqrt(dx*dx+dy*dy);
                if(d>0&&d<expected)expected=d;
            }
            Check(Math.Abs(search.Nearest(p.Item1,p.Item2)-expected)<1e-10,"KD nearest agrees with exact brute force");
        }
        Func<double,double,List<StoredHatchPolicy.P>> ring=(a,b)=>new List<StoredHatchPolicy.P>{new StoredHatchPolicy.P(a,a),new StoredHatchPolicy.P(b,a),new StoredHatchPolicy.P(b,b),new StoredHatchPolicy.P(a,b)};
        var loops=new List<List<StoredHatchPolicy.P>>{ring(0,10),ring(2,8),ring(4,6)};
        Check(Math.Abs(StoredHatchPolicy.ParityArea(StoredHatchPolicy.SelectIslandLoops(loops,0))-68)<1e-9,"normal nested islands");
        Check(Math.Abs(StoredHatchPolicy.ParityArea(StoredHatchPolicy.SelectIslandLoops(loops,1))-64)<1e-9,"outer nested islands");
        Check(Math.Abs(StoredHatchPolicy.ParityArea(StoredHatchPolicy.SelectIslandLoops(loops,2))-100)<1e-9,"ignore nested islands");
    }
    static void TestStoredHatchRecovery(){''')
])
for file in ("BUILD_MSI.ps1","src/AP.Str.XClip.csproj","revit/AP.Str.SmartImport.csproj"):
    p=root/file;s=p.read_text(encoding="utf-8-sig");assert "1.15.7" in s;p.write_text(s.replace("1.15.7","1.15.8"),encoding="utf-8")
print("Applied V1.15.8: density-safe KD nearest, island-aware stored fallback, reversed XY normals, per-pattern diagnostics and regression coverage.")
