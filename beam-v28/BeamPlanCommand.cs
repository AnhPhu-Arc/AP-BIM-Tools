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
    public class BeamPlanCommand : IExternalCommand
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
        private sealed class Plan
        {
            public Beam B;
            public double C,T,DTop,DBottom;
            public double[] Top,Bottom,Stations;
        }
        private static C.TextBox Field(C.Panel panel,string label,string value)
        {
            panel.Children.Add(new C.TextBlock{Text=label,Margin=new W.Thickness(0,8,0,2)});
            var x=new C.TextBox{Text=value,Padding=new W.Thickness(5)};panel.Children.Add(x);return x;
        }
        private static double Val(C.TextBox x)
        {
            double n;if(!double.TryParse(x.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out n)||double.IsNaN(n)||double.IsInfinity(n))throw new ArgumentException("Nhập số hợp lệ, dùng dấu chấm thập phân.");return n;
        }
        private static int Count(C.TextBox x){double n=Val(x);if(n!=Math.Truncate(n)||n<2||n>20)throw new ArgumentException("Số thanh phải là số nguyên 2–20.");return (int)n;}
        private static C.ComboBox Choice(C.Panel panel,string label,List<BarChoice> items,double target)
        {
            panel.Children.Add(new C.TextBlock{Text=label,Margin=new W.Thickness(0,8,0,2)});
            var c=new C.ComboBox{ItemsSource=items,SelectedItem=items.OrderBy(x=>Math.Abs(x.D-target)).First()};panel.Children.Add(c);return c;
        }
        private static void Paint(C.Canvas c,Plan p)
        {
            c.Children.Clear();double scale=Math.Min(260/p.B.Width,240/p.B.Height), w=p.B.Width*scale,h=p.B.Height*scale;
            Action<double,double,double,double,M.Brush,double> rect=(x,y,ww,hh,brush,t)=>{var r=new S.Rectangle{Width=ww,Height=hh,Stroke=brush,StrokeThickness=t};C.Canvas.SetLeft(r,x);C.Canvas.SetTop(r,y);c.Children.Add(r);};
            rect(20,20,w,h,M.Brushes.SlateGray,1);double edge=(p.C+p.T/2)*scale;rect(20+edge,20+edge,w-2*edge,h-2*edge,M.Brushes.DarkOrange,2);
            Action<double,double,double,M.Brush> dot=(x,y,d,brush)=>{var r=new S.Ellipse{Width=d*scale,Height=d*scale,Fill=brush};C.Canvas.SetLeft(r,20+x*scale-d*scale/2);C.Canvas.SetTop(r,20+y*scale-d*scale/2);c.Children.Add(r);};
            foreach(double x in p.Top)dot(x,p.C+p.T+p.DTop/2,p.DTop,M.Brushes.RoyalBlue);
            foreach(double x in p.Bottom)dot(x,p.B.Height-p.C-p.T-p.DBottom/2,p.DBottom,M.Brushes.SeaGreen);
            double sx=300/p.B.Length;
            rect(20,290,300,55,M.Brushes.SlateGray,1);
            foreach(double x in p.Stations){var l=new S.Line{X1=20+x*sx,X2=20+x*sx,Y1=295,Y2=340,Stroke=M.Brushes.DarkOrange,StrokeThickness=1};c.Children.Add(l);}
            var t=new C.TextBlock{Text=p.B.Width.ToString("F0")+" × "+p.B.Height.ToString("F0")+"; L="+p.B.Length.ToString("F0")+" mm; "+p.Stations.Length+" đai"};C.Canvas.SetLeft(t,20);C.Canvas.SetTop(t,360);c.Children.Add(t);
        }
        public Result Execute(ExternalCommandData data,ref string message,ElementSet elements)
        {
            try {
                var ui=data.Application.ActiveUIDocument;var doc=ui.Document;
                var selected=ui.Selection.GetElementIds().Select(id=>doc.GetElement(id)).ToList();
                if(selected.Count==0)selected=ui.Selection.PickObjects(ObjectType.Element,new Filter(),"Chọn các dầm chữ nhật thẳng ngang").Select(r=>doc.GetElement(r)).ToList();
                if(selected.Any(e=>!new Filter().AllowElement(e)))throw new ArgumentException("Chỉ chọn dầm bê tông.");
                var beams=selected.Select(Read).ToList();
                var types=new FilteredElementCollector(doc).OfClass(typeof(RebarBarType)).Cast<RebarBarType>().Select(t=>new BarChoice{Type=t,D=Diameter(t)}).Where(t=>t.D>0).OrderBy(t=>t.D).ToList();
                if(types.Count==0)throw new InvalidOperationException("Project chưa có Rebar Bar Type.");
                var win=new W.Window{Title="AP BEAM REBAR 2.8 – Kiểm tra và preview",Width=890,Height=730,MinWidth=780,MinHeight=600,WindowStartupLocation=W.WindowStartupLocation.CenterScreen};
                var grid=new C.Grid{Margin=new W.Thickness(16)};grid.ColumnDefinitions.Add(new C.ColumnDefinition{Width=new W.GridLength(320)});grid.ColumnDefinitions.Add(new C.ColumnDefinition());win.Content=grid;
                var panel=new C.StackPanel();var scroll=new C.ScrollViewer{Content=panel,VerticalScrollBarVisibility=C.ScrollBarVisibility.Auto};grid.Children.Add(scroll);
                panel.Children.Add(new C.TextBlock{Text="CẤU HÌNH NHANH · BẢN DEV",FontSize=18,FontWeight=W.FontWeights.Bold});
                var top=Choice(panel,"Thép chủ trên",types,20);var nt=Field(panel,"Số thanh trên","3");
                var bot=Choice(panel,"Thép chủ dưới",types,20);var nb=Field(panel,"Số thanh dưới","3");
                var tie=Choice(panel,"Thép đai",types,8);var cover=Field(panel,"Bảo vệ tới mặt ngoài đai (mm)","25");
                var a1=Field(panel,"Bước đai vùng gối (mm)","100");var a2=Field(panel,"Bước đai vùng nhịp (mm)","200");
                var frac=Field(panel,"Chiều dài mỗi vùng gối / L thông thủy","0.25");var offset=Field(panel,"Đai đầu cách mặt gối (mm)","50");
                var right=new C.StackPanel{Margin=new W.Thickness(16,0,0,0)};C.Grid.SetColumn(right,1);grid.Children.Add(right);
                var pick=new C.ComboBox{ItemsSource=beams.Select(b=>b.Host.Id.ToString()+" — "+b.Width.ToString("F0")+"x"+b.Height.ToString("F0")).ToList(),SelectedIndex=0};
                right.Children.Add(new C.TextBlock{Text="Nhịp được chọn ("+beams.Count+")",FontWeight=W.FontWeights.Bold});right.Children.Add(pick);
                var canvas=new C.Canvas{Width=340,Height=390,HorizontalAlignment=W.HorizontalAlignment.Left,Background=M.Brushes.White};right.Children.Add(canvas);
                var status=new C.TextBlock{TextWrapping=W.TextWrapping.Wrap,Margin=new W.Thickness(0,10,0,10)};right.Children.Add(status);
                var run=new C.Button{Content="Kiểm tra tất cả / cập nhật preview",Padding=new W.Thickness(8)};panel.Children.Add(run);
                var close=new C.Button{Content="Đóng (không thay đổi mô hình)",Margin=new W.Thickness(0,8,0,0),Padding=new W.Thickness(8)};panel.Children.Add(close);close.Click+=(s,e)=>win.Close();
                Action refresh=()=>{
                    try {
                        double c=Val(cover),d1=((BarChoice)top.SelectedItem).D,d2=((BarChoice)bot.SelectedItem).D,t=((BarChoice)tie.SelectedItem).D,f=Val(frac),o=Val(offset);
                        if(c<=0||f<=0||f>0.5||o<c+t/2)throw new ArgumentException("Kiểm tra lại lớp bảo vệ, tỷ lệ vùng và khoảng cách đai đầu.");
                        var plans=beams.Select(b=>{
                            if(b.Height-2*(c+t)-d1-d2<Math.Max(25,Math.Max(d1,d2)))throw new ArgumentException("Không đủ chiều cao bố trí 2 hàng thép.");
                            return new Plan{B=b,C=c,T=t,DTop=d1,DBottom=d2,Top=BeamRules.Row(b.Width,c,t,d1,Count(nt),true),Bottom=BeamRules.Row(b.Width,c,t,d2,Count(nb),false),Stations=BeamRules.Stations(b.Length,o,b.Length*f,b.Length*f,Val(a1),Val(a2))};
                        }).ToList();
                        Paint(canvas,plans[Math.Max(0,pick.SelectedIndex)]);
                        status.Foreground=M.Brushes.DarkGreen;
                        status.Text="Kiểm tra hình học sơ bộ: "+plans.Count+" dầm, "+plans.Sum(p=>p.Stations.Length)+" vị trí đai. Chưa kiểm tra nội lực, neo, bán kính uốn, chiều dài cắt và kháng chấn. Bản DEV chỉ đọc; chưa tạo thép.";
                    } catch(Exception ex){canvas.Children.Clear();status.Foreground=M.Brushes.DarkRed;status.Text=ex.Message;}
                };
                run.Click+=(s,e)=>refresh();pick.SelectionChanged+=(s,e)=>refresh();
                foreach(var x in new[]{nt,nb,cover,a1,a2,frac,offset})x.TextChanged+=(s,e)=>refresh();
                foreach(var x in new[]{top,bot,tie})x.SelectionChanged+=(s,e)=>refresh();
                refresh();win.ShowDialog();return Result.Succeeded;
            }catch(Autodesk.Revit.Exceptions.OperationCanceledException){return Result.Cancelled;}
            catch(Exception ex){message=ex.Message;return Result.Failed;}
        }
    }
}
