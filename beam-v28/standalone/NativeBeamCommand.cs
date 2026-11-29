using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Reflection;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;
using S = System.Windows.Shapes;

namespace APBeamV28
{
    [Transaction(TransactionMode.Manual)]
    public class NativeBeamCommand : IExternalCommand
    {
        private const double Mm = 304.8;
        private sealed class Filter : ISelectionFilter
        {
            public bool AllowElement(Element e) { return e is FamilyInstance && e.Category != null && e.Category.Id.Equals(new ElementId(BuiltInCategory.OST_StructuralFraming)); }
            public bool AllowReference(Reference r, XYZ p) { return false; }
        }
        private sealed class Beam
        {
            public Element Host;
            public Solid Solid;
            public XYZ U,V,O;
            public double X0,X1,Y0,Y1,Z0,Z1;
            public double Width { get { return (Y1-Y0)*Mm; } }
            public double Height { get { return (Z1-Z0)*Mm; } }
            public double Length { get { return (X1-X0)*Mm; } }
            public XYZ P(double x,double y,double z) { return O+U*(X0+x/Mm)+V*(Y0+y/Mm)+XYZ.BasisZ*(Z0+z/Mm); }
        }
        private sealed class BarChoice
        {
            public RebarBarType Type;
            public double D;
            public override string ToString() { return Type.Name+" ("+D.ToString("F1")+" mm)"; }
        }
        private static IEnumerable<Solid> Solids(GeometryElement ge)
        {
            if(ge==null) yield break;
            foreach(GeometryObject g in ge) {
                var s=g as Solid; if(s!=null && s.Volume>1e-8) yield return s;
                var i=g as GeometryInstance; if(i!=null) foreach(var sub in Solids(i.GetInstanceGeometry())) yield return sub;
            }
        }
        private static Beam Read(Element e)
        {
            var lc=e.Location as LocationCurve;
            var line=lc==null?null:lc.Curve as Line;
            if(line==null || Math.Abs(line.Direction.Z)>1e-6) throw new InvalidOperationException("Chỉ hỗ trợ dầm thẳng ngang.");
            if(RebarHostData.GetRebarHostData(e)==null) throw new InvalidOperationException("Dầm không phải host Rebar hợp lệ.");
            var b=new Beam {Host=e,O=line.GetEndPoint(0),U=line.Direction,V=XYZ.BasisZ.CrossProduct(line.Direction).Normalize()};
            var solids=Solids(e.get_Geometry(new Options{DetailLevel=ViewDetailLevel.Fine})).ToList();
            if(solids.Count!=1) throw new InvalidOperationException("Dầm có nhiều solid hoặc hình học không hỗ trợ.");
            b.Solid=solids[0];
            var pts=solids[0].Edges.Cast<Edge>().SelectMany(x=>x.Tessellate()).Select(p=>p-b.O).ToList();
            if(pts.Count==0) throw new InvalidOperationException("Không đọc được hình học dầm.");
            b.X0=pts.Min(p=>p.DotProduct(b.U)); b.X1=pts.Max(p=>p.DotProduct(b.U));
            b.Y0=pts.Min(p=>p.DotProduct(b.V)); b.Y1=pts.Max(p=>p.DotProduct(b.V));
            b.Z0=pts.Min(p=>p.Z); b.Z1=pts.Max(p=>p.Z);
            double volume=(b.X1-b.X0)*(b.Y1-b.Y0)*(b.Z1-b.Z0);
            if(volume<=0 || Math.Abs(solids[0].Volume-volume)>volume*0.0001)
                throw new InvalidOperationException("Dầm không phải lăng trụ chữ nhật nguyên vẹn; không dùng bounding box thay hình học.");
            return b;
        }
        private static double Diameter(RebarBarType t)
        {
            var p=t.GetType().GetProperty("BarModelDiameter")??t.GetType().GetProperty("BarDiameter");
            if(p==null) throw new InvalidOperationException("Không đọc được đường kính hình học.");
            return Convert.ToDouble(p.GetValue(t,null))*Mm;
        }
        private sealed class Spec
        {
            public Beam B;
            public BarChoice Type;
            public RebarStyle Style;
            public RebarHookType Hook;
            public XYZ Normal;
            public List<XYZ> Points;
            public string Role;
            public int Count=1;
            public double Pitch;
            public List<Solid> Concrete;
            public string Batch;
        }
        private sealed class Plan
        {
            public Beam B;
            public List<Spec> Bars=new List<Spec>();
            public double C,T;
            public double[] Stations;
        }
        private sealed class HookChoice
        {
            public RebarHookType Type;
            public override string ToString(){return Type.Name;}
        }
        private static C.TextBox Field(C.Panel panel,string label,string value)
        {
            panel.Children.Add(new C.TextBlock{Text=label,Margin=new W.Thickness(0,6,0,1)});
            var x=new C.TextBox{Text=value,Padding=new W.Thickness(4)};panel.Children.Add(x);return x;
        }
        private static C.CheckBox Flag(C.Panel panel,string text,bool value=false)
        {
            var c=new C.CheckBox{Content=text,IsChecked=value,Margin=new W.Thickness(0,7,0,3)};panel.Children.Add(c);return c;
        }
        private static double Val(C.TextBox x)
        {
            double n;if(!double.TryParse(x.Text.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out n)||double.IsNaN(n)||double.IsInfinity(n))throw new ArgumentException("Giá trị số không hợp lệ: "+x.Text);return n;
        }
        private static double Pos(C.TextBox x,bool zero=false){double n=Val(x);if(n<0||(!zero&&n==0))throw new ArgumentException("Giá trị chiều dài/bước không hợp lệ.");return n;}
        private static int Qty(C.TextBox x,int min=0,int max=20){double n=Val(x);if(n!=Math.Truncate(n)||n<min||n>max)throw new ArgumentException("Số thanh phải nguyên, trong khoảng "+min+"–"+max+".");return (int)n;}
        private static C.ComboBox Choice(C.Panel panel,string label,List<BarChoice> items,double target)
        {
            panel.Children.Add(new C.TextBlock{Text=label,Margin=new W.Thickness(0,6,0,1)});
            var c=new C.ComboBox{ItemsSource=items,SelectedItem=items.OrderBy(x=>Math.Abs(x.D-target)).First()};panel.Children.Add(c);return c;
        }
        private static BarChoice Bar(C.ComboBox c){return (BarChoice)c.SelectedItem;}
        private static void Head(C.Panel p,string s){p.Children.Add(new C.TextBlock{Text=s,FontSize=15,FontWeight=W.FontWeights.Bold,Margin=new W.Thickness(0,4,0,5)});}
        private static C.StackPanel Page(C.TabControl tabs,string title)
        {
            var p=new C.StackPanel{Margin=new W.Thickness(10)};
            tabs.Items.Add(new C.TabItem{Header=title,Content=new C.ScrollViewer{Content=p,VerticalScrollBarVisibility=C.ScrollBarVisibility.Auto}});return p;
        }
        private static List<XYZ> Points(Beam b,params double[] xyz)
        {
            var list=new List<XYZ>();for(int i=0;i<xyz.Length;i+=3)list.Add(b.P(xyz[i],xyz[i+1],xyz[i+2]));return list;
        }
        private static void Add(Plan p,BarChoice bar,string role,XYZ normal,List<XYZ> pts,RebarHookType hook=null,bool tie=false,int count=1,double pitch=0)
        {
            if(p.Bars.Count>=2500||count<1||count>10000)throw new ArgumentException("Vượt giới hạn nhóm thép.");
            if(pts.Zip(pts.Skip(1),(a,b)=>a.DistanceTo(b)*Mm).Any(l=>l<Math.Max(5,bar.D)))throw new ArgumentException("Đoạn thép quá ngắn: "+role);
            p.Bars.Add(new Spec{B=p.B,Type=bar,Role=role,Normal=normal,Points=pts,Style=tie?RebarStyle.StirrupTie:RebarStyle.Standard,Hook=hook,Count=count,Pitch=pitch});
        }
        private static double[] FitRow(Beam b,double cover,double tie,BarChoice type,int qty,bool top)
        {
            if(qty==0)return new double[0];
            if(qty==1){
                if(b.Width<2*(cover+tie)+type.D)throw new ArgumentException("Không đủ bề rộng.");
                return new[]{b.Width/2};
            }
            return BeamRules.Row(b.Width,cover,tie,type.D,qty,top);
        }
        private static List<Solid> NearbySupports(Document doc,Beam b)
        {
            var bb=b.Host.get_BoundingBox(null);
            var pad=new XYZ(4000/Mm,4000/Mm,1000/Mm);
            var outline=new Outline(bb.Min-pad,bb.Max+pad);
            var cats=new List<BuiltInCategory>{BuiltInCategory.OST_StructuralColumns,BuiltInCategory.OST_Walls,BuiltInCategory.OST_StructuralFoundation,BuiltInCategory.OST_StructuralFraming};
            var filter=new ElementMulticategoryFilter(cats);
            return new FilteredElementCollector(doc).WhereElementIsNotElementType().WherePasses(filter).WherePasses(new BoundingBoxIntersectsFilter(outline)).ToElements()
                .Where(e=>!e.Id.Equals(b.Host.Id)).SelectMany(e=>Solids(e.get_Geometry(new Options{DetailLevel=ViewDetailLevel.Fine}))).ToList();
        }
        private static bool CoveredSegment(List<Solid> solids,XYZ a,XYZ b)
        {
            if(a.DistanceTo(b)<1e-7)return true;
            var ln=Line.CreateBound(a,b);var dir=(b-a).Normalize();double len=a.DistanceTo(b);
            var intervals=new List<Tuple<double,double>>();
            foreach(var solid in solids){
                using(var opts=new SolidCurveIntersectionOptions())
                using(var hit=solid.IntersectWithCurve(ln,opts)){
                    for(int i=0;i<hit.SegmentCount;i++){
                        var seg=hit.GetCurveSegment(i);double x=(seg.GetEndPoint(0)-a).DotProduct(dir),y=(seg.GetEndPoint(1)-a).DotProduct(dir);
                        intervals.Add(Tuple.Create(Math.Min(x,y),Math.Max(x,y)));
                    }
                }
            }
            double end=0;foreach(var r in intervals.OrderBy(r=>r.Item1)){
                if(r.Item1>end+1/Mm)break;end=Math.Max(end,r.Item2);
            }
            return end>=len-1/Mm;
        }
        private static void LongBar(Plan p,BarChoice bar,string role,double y,double z,double x0,double x1,double bendL,double bendR,List<Solid> solids)
        {
            var b=p.B;
            if(x1<=x0)throw new ArgumentException("Chiều dài thép không dương: "+role);
            var pts=new List<XYZ>();
            // Explicit legs in local vertical plane, positive = upward; negative = downward.
            if(bendL!=0)pts.Add(b.P(x0,y,z+bendL));
            pts.Add(b.P(x0,y,z));pts.Add(b.P(x1,y,z));
            if(bendR!=0)pts.Add(b.P(x1,y,z+bendR));
            if(x0<0&&!CoveredSegment(solids,b.P(0,y,z),b.P(x0,y,z)))throw new ArgumentException("Neo trái vượt khỏi bê tông gối: dầm "+b.Host.Id);
            if(x1>b.Length&&!CoveredSegment(solids,b.P(b.Length,y,z),b.P(x1,y,z)))throw new ArgumentException("Neo phải vượt khỏi bê tông gối: dầm "+b.Host.Id);
            if(bendL!=0&&!CoveredSegment(solids,pts[0],pts[1]))throw new ArgumentException("Chân neo trái nằm ngoài bê tông.");
            if(bendR!=0&&!CoveredSegment(solids,pts[pts.Count-2],pts.Last()))throw new ArgumentException("Chân neo phải nằm ngoài bê tông.");
            Add(p,bar,role,b.V,pts);
            p.Bars.Last().Concrete=solids;
        }
        private static void Tie(Plan p,BarChoice bar,RebarHookType hook,string role,double station,double y0,double y1,double z0,double z1,int count=1,double pitch=0)
        {
            var b=p.B;
            if(y1-y0<4*bar.D||z1-z0<4*bar.D)throw new ArgumentException("Kích thước đai quá nhỏ: "+role);
            Add(p,bar,role,b.U,Points(b,station,y0,z1,station,y0,z0,station,y1,z0,station,y1,z1,station,y0,z1),hook,true,count,pitch);
        }
        private static IEnumerable<Tuple<double,int,double>> Runs(double[] positions)
        {
            int i=0;
            while(i<positions.Length){
                if(i+1==positions.Length){yield return Tuple.Create(positions[i],1,0.0);break;}
                double step=positions[i+1]-positions[i];int j=i+1;
                while(j+1<positions.Length&&Math.Abs(positions[j+1]-positions[j]-step)<0.0001)j++;
                yield return Tuple.Create(positions[i],j-i+1,step);i=j+1;
            }
        }
        private static Rebar Make(Document doc,Spec s,int orientation)
        {
            IList<Curve> curves=s.Points.Zip(s.Points.Skip(1),(a,b)=>(Curve)Line.CreateBound(a,b)).ToList();
            Rebar r;
#if REVIT2026PLUS
            using(var term=new BarTerminationsData(doc)){
                if(s.Hook!=null){term.HookTypeIdAtStart=s.Hook.Id;term.HookTypeIdAtEnd=s.Hook.Id;}
                term.TerminationOrientationAtStart=(orientation&1)!=0?RebarTerminationOrientation.Left:RebarTerminationOrientation.Right;
                term.TerminationOrientationAtEnd=(orientation&2)!=0?RebarTerminationOrientation.Right:RebarTerminationOrientation.Left;
                r=Rebar.CreateFromCurves(doc,s.Style,s.Type.Type,s.B.Host,s.Normal,curves,term,true,true);
            }
#else
            r=Rebar.CreateFromCurves(doc,s.Style,s.Type.Type,s.Hook,s.Hook,s.B.Host,s.Normal,curves,
                (orientation&1)!=0?RebarHookOrientation.Left:RebarHookOrientation.Right,(orientation&2)!=0?RebarHookOrientation.Right:RebarHookOrientation.Left,true,true);
#endif
            if(r==null)throw new InvalidOperationException("Revit không tạo được shape "+s.Role+". Kiểm tra Rebar Shape/Hook Type.");
            if(s.Count>1)r.GetShapeDrivenAccessor().SetLayoutAsNumberWithSpacing(s.Count,s.Pitch/Mm,true,true,true);
            var mark=r.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
            if(mark!=null&&!mark.IsReadOnly)mark.Set("AP-BEAM-1.1 | "+s.Role+" | "+s.Batch);
            return r;
        }
        private static void CheckTie(Document doc,Spec s,Rebar r,double cover)
        {
            // Validate actual centerlines including hooks, not merely the input rectangle.
            doc.Regenerate();
            if(r.Quantity!=s.Count)throw new InvalidOperationException("Số lượng Rebar thực không khớp cấu hình.");
            if(s.Style!=RebarStyle.StirrupTie){
                for(int j=0;j<s.Count;j++){
                var actual=r.GetTransformedCenterlineCurves(false,false,false,MultiplanarOption.IncludeOnlyPlanarCurves,j);
                var translation=s.Normal*(j*s.Pitch/Mm);
                if(actual.Count==0)throw new InvalidOperationException("Không đọc được hình học thanh.");
                var ep0=actual[0].GetEndPoint(0);var ep1=actual.Last().GetEndPoint(1);
                double err=Math.Min(ep0.DistanceTo(s.Points[0]+translation)+ep1.DistanceTo(s.Points.Last()+translation),ep1.DistanceTo(s.Points[0]+translation)+ep0.DistanceTo(s.Points.Last()+translation));
                if(err>4/Mm)throw new InvalidOperationException("Vị trí hai đầu thanh bị Revit thay đổi: "+s.Role);
                if(s.Concrete!=null){
                    foreach(var c in actual){
                        var points=c.Tessellate();
                        for(int i=0;i+1<points.Count;i++)if(points[i].DistanceTo(points[i+1])>doc.Application.ShortCurveTolerance&&!CoveredSegment(s.Concrete,points[i],points[i+1]))
                            throw new InvalidOperationException("Tim thép thực vượt bê tông: "+s.Role);
                    }
                }
                }
                return;
            }
            var b=s.B;var edge=(cover+s.Type.D/2)/Mm;double tol=1.5/Mm;
            foreach(int i in new[]{0,s.Count-1}.Distinct()){
                var curves=r.GetTransformedCenterlineCurves(false,false,false,MultiplanarOption.IncludeOnlyPlanarCurves,i);
                if(curves.Count==0)throw new InvalidOperationException("Không đọc được hình học đai.");
                double expectedX=(s.Points[0]-b.O).DotProduct(b.U)+i*s.Pitch/Mm;
                foreach(var q in curves.SelectMany(c=>c.Tessellate())){
                    var v=q-b.O;
                    var y=v.DotProduct(b.V);var z=v.Z;var x=v.DotProduct(b.U);
                    if(Math.Abs(x-expectedX)>tol||y<b.Y0+edge-tol||y>b.Y1-edge+tol||z<b.Z0+edge-tol||z>b.Z1-edge+tol||x<b.X0+edge-tol||x>b.X1-edge+tol)
                        throw new InvalidOperationException("Đai/móc vượt lớp bảo vệ: "+s.Role);
                }
            }
        }
        private static Rebar CreateOne(Document doc,Spec s,double cover)
        {
            Exception error=null;
            foreach(int orientation in s.Hook==null?new[]{0}:new[]{0,1,2,3}){
                using(var st=new SubTransaction(doc)){
                    st.Start();
                    try{
                        var r=Make(doc,s,orientation);
                        CheckTie(doc,s,r,cover);
                        if(st.Commit()!=TransactionStatus.Committed)throw new InvalidOperationException("Không commit được nhóm thép.");
                        return r;
                    }catch(Exception ex){error=ex;if(st.GetStatus()==TransactionStatus.Started)st.RollBack();}
                }
            }
            throw new InvalidOperationException("Dầm "+s.B.Host.Id+" / "+s.Role+": "+error.Message,error);
        }
        private static void GroupRows(Plan p)
        {
            var singles=p.Bars.Where(x=>x.Style==RebarStyle.Standard&&x.Count==1).ToList();
            var processed=new HashSet<Spec>();
            foreach(var s in singles){
                if(processed.Contains(s))continue;
                var matches=singles.Where(q=>!processed.Contains(q)&&q.Role==s.Role&&q.Type.Type.Id.Equals(s.Type.Type.Id)&&q.Points.Count==s.Points.Count
                    &&q.Normal.DotProduct(s.Normal)>0.99999
                    &&q.Points.Zip(s.Points,(a,b)=>a-b).All(d=>(d-s.Normal*d.DotProduct(s.Normal)).GetLength()<0.1/Mm)
                    &&q.Points.Zip(s.Points,(a,b)=>(a-b).DotProduct(s.Normal)).All(d=>Math.Abs(d-(q.Points[0]-s.Points[0]).DotProduct(s.Normal))<0.1/Mm))
                    .OrderBy(q=>q.Points[0].DotProduct(s.Normal)).ToList();
                if(matches.Count<2){processed.Add(s);continue;}
                double pitch=(matches[1].Points[0]-matches[0].Points[0]).DotProduct(s.Normal)*Mm;
                if(pitch<=0.1||matches.Zip(matches.Skip(1),(a,b)=>(b.Points[0]-a.Points[0]).DotProduct(s.Normal)*Mm).Any(d=>Math.Abs(d-pitch)>0.1)){processed.Add(s);continue;}
                var first=matches[0];first.Count=matches.Count;first.Pitch=pitch;
                foreach(var m in matches){processed.Add(m);if(m!=first)p.Bars.Remove(m);}
            }
        }
        private static void JoinMain(List<Plan> plans,Dictionary<ElementId,List<Solid>> supports,double c,double left,double right,double tl,double tr,double bl,double br,bool allowStep,double maxStep,double ratio)
        {
            if(ratio<6)throw new ArgumentException("Tỷ số nhấn nhỏ hơn 6:1 không được hỗ trợ trong phiên bản này.");
            var u=plans[0].B.U;var v=XYZ.BasisZ.CrossProduct(u).Normalize();
            Func<Beam,double> start=b=>Math.Min(b.P(0,b.Width/2,0).DotProduct(u),b.P(b.Length,b.Width/2,0).DotProduct(u));
            Func<Beam,double> end=b=>Math.Max(b.P(0,b.Width/2,0).DotProduct(u),b.P(b.Length,b.Width/2,0).DotProduct(u));
            double mid=plans[0].B.P(0,plans[0].B.Width/2,0).DotProduct(v);
            foreach(var p in plans){
                if(Math.Abs(Math.Abs(p.B.U.DotProduct(u))-1)>1e-7||Math.Abs(p.B.P(0,p.B.Width/2,0).DotProduct(v)-mid)>1/Mm||Math.Abs(p.B.Width-plans[0].B.Width)>1)
                    throw new ArgumentException("Chuỗi cần dầm đồng trục, cùng bề rộng. Không tự nối dầm lệch ngang hoặc rẽ nhánh.");
            }
            var ordered=plans.OrderBy(p=>start(p.B)).ToList();
            for(int i=1;i<ordered.Count;i++){
                double gap=(start(ordered[i].B)-end(ordered[i-1].B))*Mm;
                if(gap<-1||gap>1500)throw new ArgumentException("Chuỗi bị chồng hoặc cách xa quá 1500 mm; không tự nối.");
            }
            var concrete=ordered.Select(p=>p.B.Solid).Concat(ordered.SelectMany(p=>supports[p.B.Host.Id])).Distinct().ToList();
            foreach(bool top in new[]{true,false}){
                string role=top?"Thép chủ trên":"Thép chủ dưới";
                var rows=ordered.Select(p=>p.Bars.Where(s=>s.Role==role).OrderBy(s=>s.Points[0].DotProduct(v)).ToList()).ToList();
                int n=rows[0].Count;
                if(n==0||rows.Any(r=>r.Count!=n))throw new ArgumentException("Chuỗi không đồng nhất số lượng thép chủ.");
                for(int k=0;k<n;k++){
                    var bar=rows[0][k].Type;
                    var ys=rows.Select(r=>r[k].Points[0].DotProduct(v)).ToArray();
                    var zs=rows.Select(r=>r[k].Points[0].Z).ToArray();
                    if(ys.Any(y=>Math.Abs(y-ys[0])>1/Mm))throw new ArgumentException("Tim thép lệch theo ngang.");
                    double y0=ys[0],edge=(c+bar.D/2)/Mm;
                    double x0=start(ordered[0].B)+(left>0?-left/Mm:edge),x1=end(ordered.Last().B)+(right>0?right/Mm:-edge);
                    Func<double,double,XYZ> point=(x,z)=>u*x+v*y0+XYZ.BasisZ*z;
                    var pts=new List<XYZ>();
                    double legL=(top?-tl:bl)/Mm,legR=(top?-tr:br)/Mm;
                    if(legL!=0)pts.Add(point(x0,zs[0]+legL));pts.Add(point(x0,zs[0]));
                    for(int i=1;i<ordered.Count;i++){
                        double dz=zs[i]-zs[i-1];
                        if(Math.Abs(dz)<0.1/Mm)continue;
                        if(!allowStep||Math.Abs(dz)*Mm>maxStep)throw new ArgumentException("Chênh cao thép vượt giới hạn nhấn hoặc chưa bật nhấn.");
                        double prev=end(ordered[i-1].B),next=start(ordered[i].B);
                        double center=(prev+next)/2,half=Math.Max((next-prev)/2,Math.Abs(dz)*ratio/2);
                        double a=center-half,b=center+half;
                        if(a<=start(ordered[i-1].B)+edge||b>=end(ordered[i].B)-edge||a<=pts.Last().DotProduct(u)+bar.D/Mm)
                            throw new ArgumentException("Không đủ chiều dài cho đoạn nhấn.");
                        pts.Add(point(a,zs[i-1]));pts.Add(point(b,zs[i]));
                    }
                    pts.Add(point(x1,zs.Last()));if(legR!=0)pts.Add(point(x1,zs.Last()+legR));
                    // Test every complete bar path against connected concrete, plus lateral/vertical cover envelope.
                    for(int i=0;i+1<pts.Count;i++){
                        if(!CoveredSegment(concrete,pts[i],pts[i+1]))throw new ArgumentException("Chuỗi hoặc đoạn neo/nhấn vượt bê tông.");
                        double safe=Math.Max(0,c+bar.D/2-1)/Mm;
                        foreach(var off in new[]{v*safe,v*(-safe),XYZ.BasisZ*safe,XYZ.BasisZ*(-safe)})
                            if(!CoveredSegment(concrete,pts[i]+off,pts[i+1]+off))throw new ArgumentException("Không đủ bao bê tông tại chuỗi/đoạn nhấn. Điều chỉnh neo hoặc chi tiết gối.");
                    }
                    Add(ordered[0],bar,role+" liên tục",v,pts);ordered[0].Bars.Last().Concrete=concrete;
                }
                for(int i=0;i<ordered.Count;i++)foreach(var spec in rows[i])ordered[i].Bars.Remove(spec);
            }
        }
        private static ViewSection Section(Document doc,ViewFamilyType type,Beam b,double station,bool longView,int scale)
        {
            var tr=Transform.Identity;
            if(longView){
                tr.Origin=b.P(b.Length/2,b.Width/2,b.Height/2);tr.BasisX=b.U;tr.BasisY=XYZ.BasisZ;tr.BasisZ=b.U.CrossProduct(XYZ.BasisZ);
            }else{
                tr.Origin=b.P(station,b.Width/2,b.Height/2);tr.BasisX=b.V;tr.BasisY=XYZ.BasisZ;tr.BasisZ=b.U;
            }
            double w=(longView?b.Length:b.Width)/2/Mm+200/Mm,h=b.Height/2/Mm+200/Mm;
            var box=new BoundingBoxXYZ{Transform=tr,Min=new XYZ(-w,-h,-100/Mm),Max=new XYZ(w,h,(longView?b.Width+200:150)/Mm)};
            var v=ViewSection.CreateSection(doc,type.Id,box);
            v.Name="AP-DAM-"+b.Host.Id+"-"+(longView?"DOC":station.ToString("F0"))+"-"+Guid.NewGuid().ToString("N").Substring(0,6);
            v.Scale=scale;v.DetailLevel=ViewDetailLevel.Fine;return v;
        }
        private sealed class SymbolChoice
        {
            public FamilySymbol Symbol;
            public override string ToString(){return Symbol.FamilyName+": "+Symbol.Name;}
        }
        private static C.ComboBox Symbols(Document doc,C.Panel p,string label,BuiltInCategory cat)
        {
            p.Children.Add(new C.TextBlock{Text=label,Margin=new W.Thickness(0,6,0,1)});
            var items=new FilteredElementCollector(doc).OfCategory(cat).WhereElementIsElementType().OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
                .Select(x=>new SymbolChoice{Symbol=x}).OrderBy(x=>x.ToString()).ToList();
            var cb=new C.ComboBox{ItemsSource=items,SelectedIndex=items.Count>0?0:-1};p.Children.Add(cb);return cb;
        }
        private static IEnumerable<Tuple<PlanarFace,Transform>> RefFaces(GeometryElement ge,Transform tx)
        {
            if(ge==null)yield break;
            foreach(var go in ge){
                var solid=go as Solid;if(solid!=null&&solid.Volume>1e-8){
                    foreach(var f in solid.Faces){var pf=f as PlanarFace;if(pf!=null&&pf.Reference!=null)yield return Tuple.Create(pf,tx);}
                }
                var gi=go as GeometryInstance;
                if(gi!=null)foreach(var f in RefFaces(gi.GetSymbolGeometry(),tx.Multiply(gi.Transform)))yield return f;
            }
        }
        private static Reference FaceRef(Beam b,XYZ normal,double localCoord)
        {
            var faces=RefFaces(b.Host.get_Geometry(new Options{ComputeReferences=true,DetailLevel=ViewDetailLevel.Fine}),Transform.Identity);
            return faces.Where(f=>f.Item2.OfVector(f.Item1.FaceNormal).Normalize().DotProduct(normal)>0.9999)
                .Where(f=>Math.Abs((f.Item2.OfPoint(f.Item1.Origin)-b.O).DotProduct(normal)-localCoord)<2/Mm)
                .Select(f=>f.Item1.Reference).FirstOrDefault();
        }
        private static bool Dim(Document doc,ViewSection view,Reference a,Reference b,XYZ p,XYZ q)
        {
            if(a==null||b==null)return false;
            var refs=new ReferenceArray();refs.Append(a);refs.Append(b);
            return doc.Create.NewDimension(view,Line.CreateBound(p,q),refs)!=null;
        }
        private static int Dimensions(Document doc,ViewSection view,Beam b,double station,bool longitudinal)
        {
            int made=0;double offset=120;
            if(longitudinal){
                if(Dim(doc,view,FaceRef(b,-b.U,-b.X0),FaceRef(b,b.U,b.X1),b.P(0,b.Width/2,-offset),b.P(b.Length,b.Width/2,-offset)))made++;
            }else{
                if(Dim(doc,view,FaceRef(b,-b.V,-b.Y0),FaceRef(b,b.V,b.Y1),b.P(station,0,-offset),b.P(station,b.Width,-offset)))made++;
                if(Dim(doc,view,FaceRef(b,-XYZ.BasisZ,-b.Z0),FaceRef(b,XYZ.BasisZ,b.Z1),b.P(station,-offset,0),b.P(station,-offset,b.Height)))made++;
            }
            return made;
        }
        private static ViewSchedule Bbs(Document doc,string batch)
        {
            var schedule=ViewSchedule.CreateSchedule(doc,new ElementId(BuiltInCategory.OST_Rebar));
            schedule.Name="AP-BBS-"+batch;
            var def=schedule.Definition;var fields=def.GetSchedulableFields().ToList();
            var comments=fields.FirstOrDefault(f=>f.ParameterId.Equals(new ElementId(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)));
            if(comments==null)throw new InvalidOperationException("Schedule không có Comments để lọc nhóm thép AP.");
            var field=def.AddField(comments);def.AddFilter(new ScheduleFilter(field.FieldId,ScheduleFilterType.Contains,batch));
            foreach(string key in new[]{"REBAR_ELEM_BAR_MARK","REBAR_ELEM_BAR_DIAMETER","REBAR_BAR_DIAMETER","REBAR_ELEM_QUANTITY_OF_BARS","REBAR_ELEM_LENGTH","REBAR_ELEM_TOTAL_LENGTH","REBAR_ELEM_SHAPE"}){
                BuiltInParameter bip;if(!Enum.TryParse(key,out bip))continue;
                var id=new ElementId(bip);var f=fields.FirstOrDefault(x=>x.ParameterId.Equals(id));
                if(f!=null&&!def.GetFieldOrder().Select(x=>def.GetField(x)).Any(x=>x.ParameterId.Equals(id)))def.AddField(f);
            }
            if(def.GetFieldOrder().Count<3)throw new InvalidOperationException("Không đủ trường Native Rebar Schedule.");
            return schedule;
        }
        private static void PlaceOnSheet(Document doc,ViewSheet sheet,List<ViewSection> views,double reserveBottom)
        {
            var bounds=sheet.Outline;double margin=20/Mm,gap=15/Mm;
            double minX=bounds.Min.U+margin,maxX=bounds.Max.U-margin,minY=bounds.Min.V+reserveBottom/Mm+margin,maxY=bounds.Max.V-margin;
            if(maxX<=minX||maxY<=minY)throw new InvalidOperationException("Vùng đặt viewport không đủ trên khung tên.");
            double x=minX,y=maxY,rowH=0;
            foreach(var view in views){
                if(!Viewport.CanAddViewToSheet(doc,sheet.Id,view.Id))throw new InvalidOperationException("Không thể đặt view lên sheet.");
                var vp=Viewport.Create(doc,sheet.Id,view.Id,XYZ.Zero);doc.Regenerate();
                var box=vp.GetBoxOutline();var label=vp.GetLabelOutline();
                double l=Math.Min(box.MinimumPoint.X,label.MinimumPoint.X),r=Math.Max(box.MaximumPoint.X,label.MaximumPoint.X);
                double b=Math.Min(box.MinimumPoint.Y,label.MinimumPoint.Y),t=Math.Max(box.MaximumPoint.Y,label.MaximumPoint.Y);
                double w=r-l,h=t-b;
                if(x+w>maxX){x=minX;y-=rowH+gap;rowH=0;}
                if(x+w>maxX||y-h<minY)throw new InvalidOperationException("View không vừa khổ giấy. Chọn khung tên lớn hơn hoặc tỷ lệ nhỏ hơn.");
                vp.SetBoxCenter(vp.GetBoxCenter()+new XYZ(x-l,y-t,0));doc.Regenerate();
                x+=w+gap;rowH=Math.Max(rowH,h);
            }
        }
        private static int TagGroups(Document doc,ViewSection view,Beam b,double station,bool longitudinal,FamilySymbol tag,List<Tuple<Spec,Rebar>> created)
        {
            int count=0;
            var relevant=new List<Tuple<Spec,Rebar,XYZ>>();
            foreach(var item in created){
                var spec=item.Item1;var r=item.Item2;
                if(!spec.B.Host.Id.Equals(b.Host.Id)&&!spec.Role.EndsWith("liên tục",StringComparison.Ordinal))continue;
                if(spec.Role=="Con kê")continue;
                var local=spec.Points.Select(p=>new{P=p,X=(p-b.O).DotProduct(b.U)*Mm-b.X0*Mm,Y=(p-b.O).DotProduct(b.V)*Mm-b.Y0*Mm,Z=(p.Z-b.O.Z-b.Z0)*Mm}).ToList();
                if(local.Max(p=>p.X)<0||local.Min(p=>p.X)>b.Length)continue;
                if(!longitudinal&&(local.Min(p=>p.X)>station+100||local.Max(p=>p.X)+Math.Abs(spec.Normal.DotProduct(b.U))*spec.Pitch*(spec.Count-1)<station-100))continue;
                var pt=local.OrderBy(p=>Math.Abs(p.X-station)).First();
                // Keep only groups actually crossing the cross-section or visible in longitudinal view.
                if(r.get_BoundingBox(view)==null)continue;
                relevant.Add(Tuple.Create(spec,r,b.P(longitudinal?Math.Max(0,Math.Min(b.Length,pt.X)):station,Math.Max(0,Math.Min(b.Width,pt.Y)),Math.Max(0,Math.Min(b.Height,pt.Z)))));
            }
            // One group per role/type in each section, avoids over-tagging same stirrup zones.
            var chosen=relevant.GroupBy(x=>x.Item1.Role+"|"+x.Item1.Type.Type.Id).Select(g=>g.First()).ToList();
            for(int i=0;i<chosen.Count;i++){
                var item=chosen[i];var anchor=item.Item3;
                XYZ head=longitudinal?b.P(b.Length*(i+1)/(chosen.Count+1),b.Width/2,b.Height+80):b.P(station,b.Width+110,b.Height*(i+1)/(chosen.Count+1));
                var createdTag=IndependentTag.Create(doc,tag.Id,view.Id,new Reference(item.Item2),true,TagOrientation.Horizontal,anchor);
                if(createdTag!=null){createdTag.TagHeadPosition=head;count++;}
            }
            return count;
        }
        private static void Draw(Plan p,C.Canvas canvas)
        {
            canvas.Children.Clear();double factor=Math.Min(290/p.B.Width,245/p.B.Height),w=p.B.Width*factor,h=p.B.Height*factor;
            var concrete=new S.Rectangle{Width=w,Height=h,Stroke=M.Brushes.SlateGray,StrokeThickness=1};C.Canvas.SetLeft(concrete,15);C.Canvas.SetTop(concrete,15);canvas.Children.Add(concrete);
            var tie=(p.C+p.T/2)*factor;var loop=new S.Rectangle{Width=w-2*tie,Height=h-2*tie,Stroke=M.Brushes.DarkOrange,StrokeThickness=1.5};C.Canvas.SetLeft(loop,15+tie);C.Canvas.SetTop(loop,15+tie);canvas.Children.Add(loop);
            double sx=320/p.B.Length;
            foreach(var s in p.Bars){
                var start=s.Points[0]-p.B.O;var end=s.Points.Last()-p.B.O;
                if(s.Style==RebarStyle.StirrupTie){if(s.Role=="Đai chính")for(int j=0;j<s.Count;j++){double x=(start.DotProduct(p.B.U)-p.B.X0)*Mm+j*s.Pitch;canvas.Children.Add(new S.Line{X1=15+x*sx,X2=15+x*sx,Y1=295,Y2=350,Stroke=M.Brushes.DarkOrange,StrokeThickness=1});}continue;}
                if(Math.Abs((end-start).DotProduct(p.B.U))*Mm<10)continue;
                var color=s.Role.Contains("trên")?M.Brushes.RoyalBlue:s.Role.Contains("dưới")?M.Brushes.SeaGreen:M.Brushes.Purple;
                double y=(start.DotProduct(p.B.V)-p.B.Y0)*Mm,z=(p.B.Z1-start.Z)*Mm;
                double x0=(start.DotProduct(p.B.U)-p.B.X0)*Mm,x1=(end.DotProduct(p.B.U)-p.B.X0)*Mm;
                if(x0<=p.B.Length/2&&x1>=p.B.Length/2){
                    for(int j=0;j<s.Count;j++){var d=s.Type.D*factor;var dot=new S.Ellipse{Width=d,Height=d,Fill=color};C.Canvas.SetLeft(dot,15+(y+j*s.Pitch*s.Normal.DotProduct(p.B.V))*factor-d/2);C.Canvas.SetTop(dot,15+(z-j*s.Pitch*s.Normal.Z)*factor-d/2);canvas.Children.Add(dot);}
                }
                canvas.Children.Add(new S.Line{X1=15+x0*sx,X2=15+x1*sx,Y1=295+z/p.B.Height*55,Y2=295+z/p.B.Height*55,Stroke=color,StrokeThickness=1.2});
            }
            var t=new C.TextBlock{Text=p.B.Width.ToString("F0")+" × "+p.B.Height.ToString("F0")+"; L="+p.B.Length.ToString("F0")+" mm; "+p.Bars.Sum(x=>x.Count)+" thanh"};C.Canvas.SetLeft(t,15);C.Canvas.SetTop(t,365);canvas.Children.Add(t);
        }
        public Result Execute(ExternalCommandData data,ref string message,ElementSet elements)
        {
            try{
                var ui=data.Application.ActiveUIDocument;var doc=ui.Document;
                var selected=ui.Selection.GetElementIds().Select(id=>doc.GetElement(id)).ToList();
                if(selected.Count==0)selected=ui.Selection.PickObjects(ObjectType.Element,new Filter(),"Chọn dầm bê tông thẳng ngang").Select(r=>doc.GetElement(r)).ToList();
                if(selected.Count==0)return Result.Cancelled;
                if(selected.Any(e=>!new Filter().AllowElement(e)))throw new ArgumentException("Chỉ chọn dầm bê tông.");
                var beams=selected.Select(Read).ToList();
                var types=new FilteredElementCollector(doc).OfClass(typeof(RebarBarType)).Cast<RebarBarType>().Select(t=>new BarChoice{Type=t,D=Diameter(t)}).Where(t=>t.D>0).OrderBy(t=>t.D).ToList();
                if(types.Count==0)throw new InvalidOperationException("Project chưa có Rebar Bar Type.");
                var hooks=new FilteredElementCollector(doc).OfClass(typeof(RebarHookType)).Cast<RebarHookType>().Where(t=>Math.Abs(t.HookAngle-Math.PI*0.75)<0.01).Select(t=>new HookChoice{Type=t}).ToList();
                var win=new W.Window{Title="AP BEAM REBAR 1.1.0 – Tạo cốt thép",Width=1080,Height=780,MinWidth=900,MinHeight=600,WindowStartupLocation=W.WindowStartupLocation.CenterScreen};
                var root=new C.DockPanel{Margin=new W.Thickness(15)};win.Content=root;
                var bottom=new C.StackPanel{Orientation=C.Orientation.Horizontal,HorizontalAlignment=W.HorizontalAlignment.Right};C.DockPanel.SetDock(bottom,C.Dock.Bottom);root.Children.Add(bottom);
                var generate=new C.Button{Content="TẠO CỐT THÉP",Padding=new W.Thickness(25,10,25,10),Background=M.Brushes.DarkOrange,FontWeight=W.FontWeights.Bold,Margin=new W.Thickness(8)};
                var cancel=new C.Button{Content="Đóng",Padding=new W.Thickness(20,10,20,10),Margin=new W.Thickness(8)};bottom.Children.Add(generate);bottom.Children.Add(cancel);cancel.Click+=(o,e)=>win.Close();
                var grid=new C.Grid();grid.ColumnDefinitions.Add(new C.ColumnDefinition{Width=new W.GridLength(530)});grid.ColumnDefinitions.Add(new C.ColumnDefinition());root.Children.Add(grid);
                var tabs=new C.TabControl();grid.Children.Add(tabs);
                var main=Page(tabs,"Thép chủ");Head(main,"Thép dọc và lớp bảo vệ");
                var top=Choice(main,"Thép chủ trên",types,20);var nt=Field(main,"Số thanh trên","3");
                var bot=Choice(main,"Thép chủ dưới",types,20);var nb=Field(main,"Số thanh dưới","3");
                var cover=Field(main,"Bảo vệ tới ngoài đai (mm)","25");var gap=Field(main,"Khoảng hở giữa lớp (mm)","30");
                var t2=Choice(main,"Thép lớp 2 trên",types,18);var n2t=Field(main,"Số thanh lớp 2 trên (0 = tắt)","0");
                var b2=Choice(main,"Thép lớp 2 dưới",types,18);var n2b=Field(main,"Số thanh lớp 2 dưới (0 = tắt)","0");
                var anch=Page(tabs,"Neo / liên tục");Head(anch,"Neo theo chiều dài được duyệt");
                var chain=Flag(anch,"Thép chủ chạy xuyên chuỗi dầm thẳng được chọn");
                var step=Flag(anch,"Cho phép nhấn thép tại chỗ giật cấp");
                var maxStep=Field(anch,"Chênh cốt tối đa được duyệt (mm)","50");
                var slope=Field(anch,"Tỷ số chiều dài ngang / chênh cao của đoạn nhấn","6");
                anch.Children.Add(new C.TextBlock{Text="0 = thanh kết thúc trong dầm; không mặc định là đủ neo. Giá trị dương kéo qua mặt gối, kiểm tra solid gối. Chân móc nhập độ dài thực, không phải tự tính TCVN.",TextWrapping=W.TextWrapping.Wrap});
                var al=Field(anch,"Neo trái theo trục (mm)","0");var ar=Field(anch,"Neo phải theo trục (mm)","0");
                var tl=Field(anch,"Chân neo trên trái, xuống (mm)","0");var tr=Field(anch,"Chân neo trên phải, xuống (mm)","0");
                var bl=Field(anch,"Chân neo dưới trái, lên (mm)","0");var br=Field(anch,"Chân neo dưới phải, lên (mm)","0");
                var extra=Page(tabs,"Gia cường");Head(extra,"Gia cường theo chiều dài người dùng");
                var et=Choice(extra,"Gia cường trên",types,18);var net=Field(extra,"Số thanh mỗi đầu (lớp riêng)","0");
                var elt=Field(extra,"Chiều dài từ mặt gối trái (mm)","1000");var ert=Field(extra,"Chiều dài từ mặt gối phải (mm)","1000");
                var eb=Choice(extra,"Gia cường dưới giữa nhịp",types,18);var neb=Field(extra,"Số thanh (lớp riêng)","0");var emb=Field(extra,"Chiều dài giữa nhịp (mm)","1500");
                var stir=Page(tabs,"Đai");Head(stir,"Thép đai kín và phân bố");
                var tie=Choice(stir,"Đường kính đai",types,8);
                stir.Children.Add(new C.TextBlock{Text="Hook 135° (chọn loại trong project)"});var hook=new C.ComboBox{ItemsSource=hooks,SelectedIndex=hooks.Count>0?0:-1};stir.Children.Add(hook);
                var noTie=Flag(stir,"Không tạo đai (chỉ tạo thép dọc)");
                var uniform=Flag(stir,"Phân bố đều theo a2");
                var a1=Field(stir,"a1 – bước gối (mm)","100");var a2=Field(stir,"a2 – bước nhịp (mm)","200");
                var frac=Field(stir,"Tỷ lệ mỗi vùng gối / L thông thủy","0.25");
                var zoneL=Field(stir,"Vùng gối trái (mm, 0 = dùng tỷ lệ)","0");var zoneR=Field(stir,"Vùng gối phải (mm, 0 = dùng tỷ lệ)","0");
                var offset=Field(stir,"Đai đầu/cuối cách mặt gối (mm)","50");
                var inner=Flag(stir,"Đai lồng phụ kín (thêm 2 nhánh trong)");
                var special=Page(tabs,"Bổ sung");Head(special,"Thép hông, con kê và đai cục bộ");
                var web=Choice(special,"Thép hông",types,14);var wn=Field(special,"Số hàng mỗi bên (0 = tắt)","0");
                var spacer=Choice(special,"Con kê thanh ngang",types,25);var sp=Field(special,"Bước con kê (mm, 0 = tắt)","0");
                var local=Flag(special,"Thêm đai cục bộ quanh tọa độ dầm phụ");
                var locX=Field(special,"Tim giao theo chiều dài thông thủy (mm)","1000");
                var locW=Field(special,"Bề rộng dầm phụ theo trục chính (mm)","200");
                var locN=Field(special,"Số đai mỗi phía","5");var locA=Field(special,"Bước đai phụ (mm)","50");var locO=Field(special,"Cách mép dầm phụ (mm)","50");
                var bent=Flag(special,"Tạo thép vai bò tại vị trí giao nhập ở trên");
                var vb=Choice(special,"Đường kính vai bò",types,16);
                var vn=Field(special,"Số thanh vai bò","2");var tail=Field(special,"Đoạn ngang neo mỗi bên (mm)","300");
                var drawing=Page(tabs,"Bản vẽ");Head(drawing,"Tạo view Revit");
                var views=Flag(drawing,"Tạo mặt cắt dọc và 3 mặt cắt ngang");
                var scale=Field(drawing,"Tỷ lệ view","25");
                var dims=Flag(drawing,"Ghi kích thước theo mặt bê tông thật");
                var tags=Flag(drawing,"Tag nhóm thép theo Family Type trong project");
                var tagType=Symbols(doc,drawing,"Loại Rebar Tag",BuiltInCategory.OST_RebarTags);
                var sheets=Flag(drawing,"Tạo sheet riêng từng dầm và đặt view");
                var title=Symbols(doc,drawing,"Khung tên",BuiltInCategory.OST_TitleBlocks);
                var prefix=Field(drawing,"Tiền tố số sheet","AP-DAM");var reserve=Field(drawing,"Chừa đáy khung tên trên giấy (mm)","55");
                var bbs=Flag(drawing,"Tạo Native Rebar Schedule (BBS)");
                drawing.Children.Add(new C.TextBlock{Text="Tag/Dim tự động cơ sở; nếu Family không phù hợp hoặc tham chiếu không hợp lệ sẽ báo, giữ nguyên thép đã tạo. Chưa có 6 layout preset hoàn chỉnh.",TextWrapping=W.TextWrapping.Wrap});
                var right=new C.StackPanel{Margin=new W.Thickness(12,0,0,0)};C.Grid.SetColumn(right,1);grid.Children.Add(right);
                var pick=new C.ComboBox{ItemsSource=beams.Select(b=>b.Host.Id+" — "+b.Width.ToString("F0")+"×"+b.Height.ToString("F0")).ToList(),SelectedIndex=0};right.Children.Add(new C.TextBlock{Text="Dầm đã chọn: "+beams.Count,FontWeight=W.FontWeights.Bold});right.Children.Add(pick);
                var canvas=new C.Canvas{Width=370,Height=400,Background=M.Brushes.White,HorizontalAlignment=W.HorizontalAlignment.Left};right.Children.Add(canvas);
                var status=new C.TextBlock{TextWrapping=W.TextWrapping.Wrap,Margin=new W.Thickness(0,8,0,8)};right.Children.Add(status);
                var refresh=new C.Button{Content="Cập nhật cấu hình / xem mặt cắt",Padding=new W.Thickness(6)};right.Children.Add(refresh);
                var approved=Flag(right,"Xác nhận dùng cấu tạo đã được kỹ sư duyệt");
                var replace=Flag(right,"Tạo lại: chỉ thay thế thép AP Beam đã tạo");
                var supports=new Dictionary<ElementId,List<Solid>>();
                Func<List<Plan>> build=()=>{
                    double c=Pos(cover),g=Pos(gap),dt=Bar(top).D,db=Bar(bot).D,t=Bar(tie).D,o=Pos(offset);
                    if(c<15)throw new ArgumentException("Lớp bảo vệ dưới 15 mm: không hỗ trợ trong cấu hình này.");
                    int nTop=Qty(nt,2),nBottom=Qty(nb,2),nTop2=Qty(n2t),nBottom2=Qty(n2b),nExtra=Qty(net),nMid=Qty(neb),nWeb=Qty(wn,0,8);
                    double left=Pos(al,true),rightLen=Pos(ar,true),lt=Pos(tl,true),rt=Pos(tr,true),lb=Pos(bl,true),rb=Pos(br,true);
                    bool continuous=chain.IsChecked==true;
                    if(continuous&&beams.Count<2)throw new ArgumentException("Chọn ít nhất hai dầm trong chuỗi liên tục.");
                    if(step.IsChecked==true&&!continuous)throw new ArgumentException("Nhấn thép yêu cầu chọn chuỗi dầm liên tục.");
                    if(left>4000||rightLen>4000)throw new ArgumentException("Neo vượt phạm vi tìm gối 4000 mm.");
                    if(g<25)throw new ArgumentException("Hở giữa lớp phải ít nhất 25 mm, còn cần kiểm tra đường kính.");
                    var hs=hook.SelectedItem as HookChoice;
                    if(noTie.IsChecked!=true&&hs==null)throw new ArgumentException("Cần chọn Hook Type 135° trước khi tạo đai.");
                    if(noTie.IsChecked==true&&(inner.IsChecked==true||local.IsChecked==true))throw new ArgumentException("Đai phụ yêu cầu đai chính.");
                    var plans=new List<Plan>();
                    foreach(var b in beams){
                        var p=new Plan{B=b,C=c,T=t};plans.Add(p);
                        double zt=b.Height-c-t-dt/2,zb=c+t+db/2,endT=c+dt/2,endB=c+db/2;
                        double zTop2=zt-dt/2-g-Bar(t2).D/2,zBottom2=zb+db/2+g+Bar(b2).D/2;
                        double topInner=zt-dt/2,bottomInner=zb+db/2;
                        if(nTop2>0){if(g<Math.Max(dt,Bar(t2).D))throw new ArgumentException("Khoảng hở lớp trên nhỏ hơn đường kính.");topInner=zTop2-Bar(t2).D/2;}
                        if(nBottom2>0){if(g<Math.Max(db,Bar(b2).D))throw new ArgumentException("Khoảng hở lớp dưới nhỏ hơn đường kính.");bottomInner=zBottom2+Bar(b2).D/2;}
                        double ze=topInner-g-Bar(et).D/2,zm=bottomInner+g+Bar(eb).D/2;
                        if(nExtra>0){if(g<Math.Max(nTop2>0?Bar(t2).D:dt,Bar(et).D))throw new ArgumentException("Hở lớp gia cường trên nhỏ hơn đường kính.");topInner=ze-Bar(et).D/2;}
                        if(nMid>0){if(g<Math.Max(nBottom2>0?Bar(b2).D:db,Bar(eb).D))throw new ArgumentException("Hở lớp gia cường dưới nhỏ hơn đường kính.");bottomInner=zm+Bar(eb).D/2;}
                        if(topInner-bottomInner<Math.Max(25,new[]{dt,db,nTop2>0?Bar(t2).D:0,nBottom2>0?Bar(b2).D:0,nExtra>0?Bar(et).D:0,nMid>0?Bar(eb).D:0}.Max()))throw new ArgumentException("Không đủ chiều cao thông thủy giữa nhóm trên/dưới: "+b.Host.Id);
                        if(!supports.ContainsKey(b.Host.Id))supports[b.Host.Id]=continuous||left+rightLen+lt+rt+lb+rb>0?NearbySupports(doc,b):new List<Solid>();
                        var solids=new List<Solid>(supports[b.Host.Id]);solids.Add(b.Solid);
                        Action<BarChoice,int,bool,double,string,double,double,double,double> row=(bar,n,isTop,z,role,x0,x1,bL,bR)=>{
                            foreach(double y in FitRow(b,c,t,bar,n,isTop))LongBar(p,bar,role,y,z,x0,x1,bL,bR,solids);
                        };
                        row(Bar(top),nTop,true,zt,"Thép chủ trên",!continuous&&left>0?-left:endT,!continuous&&rightLen>0?b.Length+rightLen:b.Length-endT,continuous?0:-lt,continuous?0:-rt);
                        row(Bar(bot),nBottom,false,zb,"Thép chủ dưới",!continuous&&left>0?-left:endB,!continuous&&rightLen>0?b.Length+rightLen:b.Length-endB,continuous?0:lb,continuous?0:rb);
                        if(nTop2>0)row(Bar(t2),nTop2,true,zTop2,"Thép lớp 2 trên",c+Bar(t2).D/2,b.Length-c-Bar(t2).D/2,0,0);
                        if(nBottom2>0)row(Bar(b2),nBottom2,false,zBottom2,"Thép lớp 2 dưới",c+Bar(b2).D/2,b.Length-c-Bar(b2).D/2,0,0);
                        if(nExtra>0){
                            double el=Pos(elt),er=Pos(ert),edge=c+Bar(et).D/2;
                            if(el+er>b.Length-2*edge)throw new ArgumentException("Hai vùng gia cường trên chồng nhau.");
                            row(Bar(et),nExtra,true,ze,"Gia cường trên trái",!continuous&&left>0?-left:edge,edge+el,0,0);
                            row(Bar(et),nExtra,true,ze,"Gia cường trên phải",b.Length-edge-er,!continuous&&rightLen>0?b.Length+rightLen:b.Length-edge,0,0);
                        }
                        if(nMid>0){double len=Pos(emb);if(len>b.Length-2*(c+Bar(eb).D/2))throw new ArgumentException("Gia cường dưới dài hơn vùng khả dụng.");row(Bar(eb),nMid,false,zm,"Gia cường dưới giữa",(b.Length-len)/2,(b.Length+len)/2,0,0);}
                        if(nWeb>0){
                            double d=Bar(web).D,edge=c+t+d/2;
                            if(topInner-bottomInner<(nWeb+1)*(d+Math.Max(d,25)))throw new ArgumentException("Không đủ không gian thép hông.");
                            for(int i=1;i<=nWeb;i++){double z=bottomInner+(topInner-bottomInner)*i/(nWeb+1);
                                foreach(var y in new[]{edge,b.Width-edge})LongBar(p,Bar(web),"Thép hông",y,z,c+d/2,b.Length-c-d/2,0,0,solids);}
                        }
                        if(bent.IsChecked==true){
                            if(beams.Count!=1)throw new ArgumentException("Vai bò: chọn một dầm chính và nhập tọa độ giao, tránh áp cùng vị trí cho các dầm khác.");
                            var bar=Bar(vb);double d=bar.D,x=Pos(locX),w=Pos(locW),leg=Pos(tail);
                            double high=topInner-g-d/2,low=bottomInner+g+d/2;
                            double dz=high-low;
                            if(dz<Math.Max(4*d,40))throw new ArgumentException("Không đủ chiều cao bố trí vai bò.");
                            double x0=x-w/2-dz-leg,x1=x+w/2+dz+leg;
                            if(x0<c+d/2||x1>b.Length-c-d/2)throw new ArgumentException("Vai bò/neo vượt bê tông.");
                            foreach(double y in FitRow(b,c,t,bar,Qty(vn,1,8),true)){
                                Add(p,bar,"Vai bò 45°",b.V,Points(b,x0,y,high,x-w/2-dz,y,high,x-w/2,y,low,x+w/2,y,low,x+w/2+dz,y,high,x1,y,high));
                                p.Bars.Last().Concrete=new List<Solid>{b.Solid};
                            }
                        }
                        double spacing=Pos(sp,true);
                        if(spacing>0){
                            if(nTop2+nBottom2==0)throw new ArgumentException("Con kê chỉ hỗ trợ khi có lớp 2.");
                            double d=Bar(spacer).D,edge=c+t+d/2;
                            if(g+0.001<d)throw new ArgumentException("Đường kính con kê vượt hở giữa lớp.");
                            var zs=new List<double>();if(nBottom2>0)zs.Add(zb+db/2+d/2);if(nTop2>0)zs.Add(zt-dt/2-d/2);
                            double begin=Math.Max(o,c+d/2),finish=b.Length-begin;
                            if(finish<begin)throw new ArgumentException("Không đủ chiều dài cho con kê.");
                            foreach(double z in zs)for(double x=begin;x<=finish+0.001;x+=spacing){Add(p,Bar(spacer),"Con kê",XYZ.BasisZ,Points(b,x,edge,z,x,b.Width-edge,z));}
                        }
                        if(noTie.IsChecked!=true){
                            double s1=Pos(a1),s2=Pos(a2),f=Pos(frac,true);
                            if(o<c+t/2||o>=b.Length/2)throw new ArgumentException("Vị trí đai đầu/cuối không hợp lệ.");
                            double l=Pos(zoneL,true),r=Pos(zoneR,true);if(l==0)l=b.Length*f;if(r==0)r=b.Length*f;
                            var stations=uniform.IsChecked==true?BeamRules.Stations(b.Length,o,o,o,s2,s2):BeamRules.Stations(b.Length,o,l,r,s1,s2);
                            if(local.IsChecked==true){
                                if(beams.Count!=1)throw new ArgumentException("Đai dầm phụ: chỉ nhập tọa độ cho một dầm mỗi lần.");
                                double x=Pos(locX),w=Pos(locW),a=Pos(locA),d=Pos(locO,true);int n=Qty(locN,1,50);
                                var specialPos=new List<double>();
                                for(int i=0;i<n;i++){specialPos.Add(x-w/2-d-i*a);specialPos.Add(x+w/2+d+i*a);}
                                if(specialPos.Any(v=>v<o||v>b.Length-o))throw new ArgumentException("Vùng đai cục bộ vượt nhịp.");
                                stations=stations.Where(v=>!specialPos.Any(u=>Math.Abs(u-v)<t)).Concat(specialPos).OrderBy(v=>v).ToArray();
                            }
                            if(stations.Zip(stations.Skip(1),(a,bx)=>bx-a).Any(v=>v<t-0.001))throw new ArgumentException("Đai trùng hoặc quá sát.");
                            p.Stations=stations;double q=c+t/2;
                            foreach(var run in Runs(stations))Tie(p,Bar(tie),hs.Type,"Đai chính",run.Item1,q,b.Width-q,q,b.Height-q,run.Item2,run.Item3);
                            if(inner.IsChecked==true){
                                if(nTop<4||nBottom<4)throw new ArgumentException("Đai lồng phụ cần ít nhất 4 thanh trên và dưới để chọn nhánh trong.");
                                var yt=FitRow(b,c,t,Bar(top),nTop,true);var yb=FitRow(b,c,t,Bar(bot),nBottom,false);
                                double y0=Math.Min(yt[1]-dt/2,yb[1]-db/2)-t/2,y1=Math.Max(yt[nTop-2]+dt/2,yb[nBottom-2]+db/2)+t/2;
                                foreach(var run in Runs(stations))Tie(p,Bar(tie),hs.Type,"Đai lồng phụ",run.Item1,y0,y1,q+t,b.Height-q-t,run.Item2,run.Item3);
                            }
                        }
                    }
                    if(continuous)JoinMain(plans,supports,c,left,rightLen,lt,rt,lb,rb,step.IsChecked==true,Pos(maxStep),Pos(slope));
                    foreach(var p in plans)GroupRows(p);
                    return plans;
                };
                List<Plan> ready=null;
                Action update=()=>{try{ready=build();Draw(ready[Math.Max(0,pick.SelectedIndex)],canvas);status.Foreground=M.Brushes.DarkGreen;status.Text="Cấu hình: "+ready.Count+" dầm, "+ready.Sum(p=>p.Bars.Count)+" nhóm / "+ready.Sum(p=>p.Bars.Sum(b=>b.Count))+" thanh. Sẽ tạo Native Rebar. Kiểm tra hình học sơ bộ; không thay thế tính toán chịu lực và neo.";generate.IsEnabled=true;}catch(Exception ex){ready=null;canvas.Children.Clear();status.Foreground=M.Brushes.DarkRed;status.Text=ex.Message;generate.IsEnabled=true;}};
                bool create=false;
                refresh.Click+=(o,e)=>update();pick.SelectionChanged+=(o,e)=>update();
                generate.Click+=(o,e)=>{
                    supports.Clear();update();if(ready==null)return;
                    if(approved.IsChecked!=true){W.MessageBox.Show("Xác nhận cấu tạo đã được kỹ sư duyệt trước khi ghi mô hình.");return;}
                    create=true;win.DialogResult=true;
                };
                update();win.ShowDialog();if(!create||ready==null)return Result.Cancelled;
                // Refuse to overwrite any existing host reinforcement. No destructive rerun.
                var hostIds=new HashSet<ElementId>(beams.Select(b=>b.Host.Id));
                var existing=new FilteredElementCollector(doc).OfClass(typeof(Rebar)).Cast<Rebar>().Where(r=>hostIds.Contains(r.GetHostId())).ToList();
                if(existing.Count>0 && (replace.IsChecked!=true||existing.Any(r=>!(r.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString()??"").StartsWith("AP-BEAM-1.1 | ",StringComparison.Ordinal))))
                    throw new InvalidOperationException("Dầm có thép cũ. Chỉ cho thay thế khi toàn bộ thép host được nhận diện là AP Beam; thép khác được bảo vệ.");
                var created=new List<ElementId>();var made=new List<Tuple<Spec,Rebar>>();int viewCount=0,dimCount=0,tagCount=0,sheetCount=0,scheduleCount=0;string docsError="";string batch=Guid.NewGuid().ToString("N").Substring(0,10);
                using(var tx=new Transaction(doc,"AP Beam Rebar 1.1 – Native")){
                    tx.Start();
                    try{
                        if(existing.Count>0)doc.Delete(existing.Select(r=>r.Id).ToList());
                        foreach(var p in ready)foreach(var spec in p.Bars){spec.Batch=batch;var r=CreateOne(doc,spec,p.C);created.Add(r.Id);made.Add(Tuple.Create(spec,r));}
                        if(tx.Commit()!=TransactionStatus.Committed)throw new InvalidOperationException("Revit không commit giao dịch.");
                    }catch{if(tx.GetStatus()==TransactionStatus.Started)tx.RollBack();throw;}
                }
                if(views.IsChecked==true||sheets.IsChecked==true||dims.IsChecked==true||tags.IsChecked==true||bbs.IsChecked==true){
                    using(var tx=new Transaction(doc,"AP Beam Rebar 1.1 – Documentation")){
                        tx.Start();
                        try{
                            bool anyView=views.IsChecked==true||sheets.IsChecked==true||dims.IsChecked==true||tags.IsChecked==true;
                            if(anyView){
                                int vs=Qty(scale,1,200);
                                var vt=new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().FirstOrDefault(v=>v.ViewFamily==ViewFamily.Section);
                                if(vt==null)throw new InvalidOperationException("Không có ViewFamilyType Section.");
                                foreach(var p in ready){
                                    var list=new List<ViewSection>();var cuts=new[]{0.0,p.B.Length*0.1,p.B.Length*0.5,p.B.Length*0.9};
                                    for(int i=0;i<cuts.Length;i++){
                                        bool longitudinal=i==0;var v=Section(doc,vt,p.B,cuts[i],longitudinal,vs);list.Add(v);viewCount++;doc.Regenerate();
                                        if(dims.IsChecked==true){
                                            using(var st=new SubTransaction(doc)){st.Start();try{int n=Dimensions(doc,v,p.B,cuts[i],longitudinal);if(st.Commit()==TransactionStatus.Committed)dimCount+=n;}catch{if(st.GetStatus()==TransactionStatus.Started)st.RollBack();}}
                                        }
                                        if(tags.IsChecked==true){
                                            var symbol=tagType.SelectedItem as SymbolChoice;
                                            if(symbol==null)throw new InvalidOperationException("Chọn Rebar Tag Type.");
                                            using(var st=new SubTransaction(doc)){st.Start();try{int n=TagGroups(doc,v,p.B,cuts[i],longitudinal,symbol.Symbol,made);if(st.Commit()==TransactionStatus.Committed)tagCount+=n;}catch{if(st.GetStatus()==TransactionStatus.Started)st.RollBack();}}
                                        }
                                    }
                                    if(sheets.IsChecked==true){
                                        var symbol=title.SelectedItem as SymbolChoice;if(symbol==null)throw new InvalidOperationException("Chọn khung tên.");
                                        var sheet=ViewSheet.Create(doc,symbol.Symbol.Id);sheet.SheetNumber=prefix.Text.Trim()+"-"+p.B.Host.Id;sheet.Name="CHI TIẾT DẦM "+p.B.Host.Id;
                                        doc.Regenerate();PlaceOnSheet(doc,sheet,list,Pos(reserve,true));sheetCount++;
                                    }
                                }
                            }
                            if(bbs.IsChecked==true){Bbs(doc,batch);scheduleCount++;}
                            if(tx.Commit()!=TransactionStatus.Committed)throw new InvalidOperationException("Không commit bản vẽ.");
                        }catch(Exception ex){if(tx.GetStatus()==TransactionStatus.Started)tx.RollBack();viewCount=dimCount=tagCount=sheetCount=scheduleCount=0;docsError="\nBản vẽ không tạo được: "+ex.Message;}
                    }
                }
                ui.Selection.SetElementIds(created);
                TaskDialog.Show("AP Beam Rebar","Đã tạo "+created.Count+" nhóm Native Rebar / "+ready.Sum(p=>p.Bars.Sum(b=>b.Count))+" thanh; "+viewCount+" view, "+dimCount+" dim, "+tagCount+" tag, "+sheetCount+" sheet, "+scheduleCount+" BBS."+docsError+"\nKiểm tra neo, móc và va chạm trước khi phát hành.");
                return Result.Succeeded;
            }catch(Autodesk.Revit.Exceptions.OperationCanceledException){return Result.Cancelled;}
            catch(Exception ex){message=ex.Message;return Result.Failed;}
        }
    }
}
