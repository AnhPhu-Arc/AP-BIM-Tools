using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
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
        private const double Mm = BeamGeometry.MmPerFoot;

        private sealed class Filter : ISelectionFilter
        {
            public bool AllowElement(Element e)
            {
                return e is FamilyInstance
                    && e.Category != null
                    && e.Category.Id.Equals(new ElementId(BuiltInCategory.OST_StructuralFraming));
            }

            public bool AllowReference(Reference r, XYZ p) { return false; }
        }

        private sealed class BarChoice
        {
            public RebarBarType Type;
            public double D;
            public override string ToString() { return Type.Name + " (" + D.ToString("F1") + " mm)"; }
        }

        private sealed class GradeChoice<T>
        {
            public T Value;
            public string Label;
            public override string ToString() { return Label; }
        }

        private static IEnumerable<Solid> Solids(GeometryElement ge)
        {
            if (ge == null) yield break;
            foreach (GeometryObject g in ge)
            {
                var s = g as Solid;
                if (s != null && s.Volume > 1e-8) yield return s;
                var i = g as GeometryInstance;
                if (i != null)
                {
                    foreach (var sub in Solids(i.GetInstanceGeometry()))
                        yield return sub;
                }
            }
        }

        private static BeamGeometry Read(Element e)
        {
            var lc = e.Location as LocationCurve;
            var line = lc == null ? null : lc.Curve as Line;
            if (line == null || Math.Abs(line.Direction.Z) > 1e-6)
                throw new InvalidOperationException("Chỉ hỗ trợ dầm thẳng ngang.");
            if (RebarHostData.GetRebarHostData(e) == null)
                throw new InvalidOperationException("Dầm không phải host Rebar hợp lệ.");

            var b = new BeamGeometry
            {
                Host = e,
                O = line.GetEndPoint(0),
                U = line.Direction,
                V = XYZ.BasisZ.CrossProduct(line.Direction).Normalize()
            };

            var solids = Solids(e.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine })).ToList();
            if (solids.Count != 1)
                throw new InvalidOperationException("Dầm có nhiều solid hoặc hình học không hỗ trợ.");

            var pts = solids[0].Edges.Cast<Edge>().SelectMany(x => x.Tessellate()).Select(p => p - b.O).ToList();
            if (pts.Count == 0)
                throw new InvalidOperationException("Không đọc được hình học dầm.");

            b.X0 = pts.Min(p => p.DotProduct(b.U));
            b.X1 = pts.Max(p => p.DotProduct(b.U));
            b.Y0 = pts.Min(p => p.DotProduct(b.V));
            b.Y1 = pts.Max(p => p.DotProduct(b.V));
            b.Z0 = pts.Min(p => p.Z);
            b.Z1 = pts.Max(p => p.Z);

            double volume = (b.X1 - b.X0) * (b.Y1 - b.Y0) * (b.Z1 - b.Z0);
            if (volume <= 0 || Math.Abs(solids[0].Volume - volume) > volume * 0.0001)
                throw new InvalidOperationException("Dầm không phải lăng trụ chữ nhật nguyên vẹn; không dùng bounding box thay hình học.");

            return b;
        }

        private static double Diameter(RebarBarType t)
        {
            var p = t.GetType().GetProperty("BarModelDiameter") ?? t.GetType().GetProperty("BarDiameter");
            if (p == null) throw new InvalidOperationException("Không đọc được đường kính hình học.");
            return Convert.ToDouble(p.GetValue(t, null)) * Mm;
        }

        private static C.TextBox Field(C.Panel panel, string label, string value)
        {
            panel.Children.Add(new C.TextBlock { Text = label, Margin = new W.Thickness(0, 6, 0, 2) });
            var x = new C.TextBox { Text = value, Padding = new W.Thickness(4) };
            panel.Children.Add(x);
            return x;
        }

        private static C.ComboBox Choice(C.Panel panel, string label, List<BarChoice> items, double target)
        {
            panel.Children.Add(new C.TextBlock { Text = label, Margin = new W.Thickness(0, 6, 0, 2) });
            var c = new C.ComboBox
            {
                ItemsSource = items,
                SelectedItem = items.OrderBy(x => Math.Abs(x.D - target)).First()
            };
            panel.Children.Add(c);
            return c;
        }

        private static C.ComboBox EnumChoice<T>(C.Panel panel, string label, List<GradeChoice<T>> items, T defaultValue)
        {
            panel.Children.Add(new C.TextBlock { Text = label, Margin = new W.Thickness(0, 6, 0, 2) });
            var c = new C.ComboBox
            {
                ItemsSource = items,
                SelectedItem = items.FirstOrDefault(x => EqualityComparer<T>.Default.Equals(x.Value, defaultValue)) ?? items[0]
            };
            panel.Children.Add(c);
            return c;
        }

        private static C.TextBlock SectionHeader(C.Panel panel, string title)
        {
            var tb = new C.TextBlock
            {
                Text = title,
                FontWeight = W.FontWeights.Bold,
                Foreground = M.Brushes.Navy,
                Margin = new W.Thickness(0, 10, 0, 2)
            };
            panel.Children.Add(tb);
            return tb;
        }

        private static double Val(C.TextBox x, string fieldName)
        {
            double n;
            if (!double.TryParse(x.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out n) || double.IsNaN(n) || double.IsInfinity(n))
                throw new ArgumentException(fieldName + ": nhập số hợp lệ, dùng dấu chấm thập phân.");
            return n;
        }

        private static int CountRequired(C.TextBox x, string fieldName)
        {
            double n = Val(x, fieldName);
            if (n != Math.Truncate(n) || n < 2 || n > 20)
                throw new ArgumentException(fieldName + ": số thanh phải là số nguyên 2–20.");
            return (int)n;
        }

        private static int CountOptional(C.TextBox x, string fieldName)
        {
            double n = Val(x, fieldName);
            if (n != Math.Truncate(n) || (n != 0 && (n < 2 || n > 20)))
                throw new ArgumentException(fieldName + ": số thanh phải bằng 0 hoặc số nguyên 2–20.");
            return (int)n;
        }

        private static void Paint(C.Canvas c, BeamRebarSpec spec)
        {
            c.Children.Clear();
            BeamGeometry b = spec.Beam;

            // --- 1. Cross Section (Top-Left area) ---
            double secBoxW = 220.0;
            double secBoxH = 210.0;
            double scale = Math.Min(secBoxW / b.Width, secBoxH / b.Height);
            double w = b.Width * scale;
            double h = b.Height * scale;
            double ox = 24.0 + (secBoxW - w) / 2.0;
            double oy = 24.0 + (secBoxH - h) / 2.0;

            Action<double, double, double, double, M.Brush, double> rect = (x, y, ww, hh, brush, thick) =>
            {
                var r = new S.Rectangle { Width = Math.Max(1, ww), Height = Math.Max(1, hh), Stroke = brush, StrokeThickness = thick };
                C.Canvas.SetLeft(r, x);
                C.Canvas.SetTop(r, y);
                c.Children.Add(r);
            };

            Action<double, double, double, M.Brush> dot = (yMm, zMm, dMm, brush) =>
            {
                double diaPx = Math.Max(4.0, dMm * scale);
                double cx = ox + yMm * scale;
                double cy = oy + (b.Height - zMm) * scale;
                var r = new S.Ellipse { Width = diaPx, Height = diaPx, Fill = brush };
                C.Canvas.SetLeft(r, cx - diaPx / 2.0);
                C.Canvas.SetTop(r, cy - diaPx / 2.0);
                c.Children.Add(r);
            };

            // Concrete & stirrup outline
            rect(ox, oy, w, h, M.Brushes.SlateGray, 1.5);
            double stirEdge = (spec.CoverMm + spec.TieDiameterMm / 2.0) * scale;
            rect(ox + stirEdge, oy + stirEdge, w - 2.0 * stirEdge, h - 2.0 * stirEdge, M.Brushes.DarkOrange, 2.0);

            // Top L1 & L2
            if (spec.TopL1Y != null)
                foreach (double y in spec.TopL1Y) dot(y, spec.ZTopL1, spec.TopL1D, M.Brushes.RoyalBlue);
            if (spec.TopL2Y != null)
                foreach (double y in spec.TopL2Y) dot(y, spec.ZTopL2, spec.TopL2D, M.Brushes.DeepSkyBlue);

            // Top Extra (shown in Crimson on cross-section if enabled)
            if (spec.EnableTopExtraLeft && spec.TopExtraLeftY != null)
                foreach (double y in spec.TopExtraLeftY) dot(y, spec.ZTopL2, spec.TopExtraD, M.Brushes.Crimson);
            else if (spec.EnableTopExtraRight && spec.TopExtraRightY != null)
                foreach (double y in spec.TopExtraRightY) dot(y, spec.ZTopL2, spec.TopExtraD, M.Brushes.Crimson);

            // Bottom L1 & L2
            if (spec.BotL1Y != null)
                foreach (double y in spec.BotL1Y) dot(y, spec.ZBotL1, spec.BotL1D, M.Brushes.SeaGreen);
            if (spec.BotL2Y != null)
                foreach (double y in spec.BotL2Y) dot(y, spec.ZBotL2, spec.BotL2D, M.Brushes.MediumSeaGreen);

            // Bottom Extra Span (shown in DarkOliveGreen)
            if (spec.EnableBotExtraSpan && spec.BotExtraSpanY != null)
                foreach (double y in spec.BotExtraSpanY) dot(y, spec.ZBotL2, spec.BotExtraD, M.Brushes.DarkOliveGreen);

            // Side / Skin bars (Purple)
            if (spec.EnableSideBars && spec.SideBarZ != null && spec.SideBarZ.Length > 0)
            {
                double yLeft = spec.CoverMm + spec.TieDiameterMm + spec.SideBarD / 2.0;
                double yRight = b.Width - (spec.CoverMm + spec.TieDiameterMm + spec.SideBarD / 2.0);
                foreach (double zs in spec.SideBarZ)
                {
                    dot(yLeft, zs, spec.SideBarD, M.Brushes.Purple);
                    dot(yRight, zs, spec.SideBarD, M.Brushes.Purple);
                }
            }

            // Legend (Top-Right area next to cross-section)
            double legX = 270.0;
            double legY = 24.0;
            Action<string, M.Brush> addLegend = (text, brush) =>
            {
                var sw = new S.Rectangle { Width = 12, Height = 12, Fill = brush };
                C.Canvas.SetLeft(sw, legX);
                C.Canvas.SetTop(sw, legY + 2);
                c.Children.Add(sw);
                var tb = new C.TextBlock { Text = text, FontSize = 11 };
                C.Canvas.SetLeft(tb, legX + 18);
                C.Canvas.SetTop(tb, legY);
                c.Children.Add(tb);
                legY += 20;
            };

            addLegend("Thép trên L1 (" + (spec.TopL1Y != null ? spec.TopL1Y.Length : 0) + "D" + spec.TopL1D.ToString("F0") + ")", M.Brushes.RoyalBlue);
            if (spec.TopL2Y != null && spec.TopL2Y.Length > 0)
                addLegend("Thép trên L2 (" + spec.TopL2Y.Length + "D" + spec.TopL2D.ToString("F0") + ")", M.Brushes.DeepSkyBlue);
            if (spec.EnableTopExtraLeft || spec.EnableTopExtraRight)
                addLegend("Tăng cường gối (L2, D" + spec.TopExtraD.ToString("F0") + ")", M.Brushes.Crimson);
            addLegend("Thép dưới L1 (" + (spec.BotL1Y != null ? spec.BotL1Y.Length : 0) + "D" + spec.BotL1D.ToString("F0") + ")", M.Brushes.SeaGreen);
            if (spec.BotL2Y != null && spec.BotL2Y.Length > 0)
                addLegend("Thép dưới L2 (" + spec.BotL2Y.Length + "D" + spec.BotL2D.ToString("F0") + ")", M.Brushes.MediumSeaGreen);
            if (spec.EnableBotExtraSpan)
                addLegend("Tăng cường nhịp (L2, D" + spec.BotExtraD.ToString("F0") + ")", M.Brushes.DarkOliveGreen);
            if (spec.EnableSideBars && spec.SideBarZ != null && spec.SideBarZ.Length > 0)
                addLegend("Thép giá (" + (spec.SideBarZ.Length * 2) + "D" + spec.SideBarD.ToString("F0") + ")", M.Brushes.Purple);
            addLegend("Thép đai (" + (spec.StirrupStations != null ? spec.StirrupStations.Length : 0) + " đai D" + spec.TieDiameterMm.ToString("F0") + ")", M.Brushes.DarkOrange);

            // --- 2. Longitudinal Elevation (Bottom area) ---
            double ex = 24.0;
            double ey = 262.0;
            double ew = 460.0;
            double eh = 96.0;
            double sx = ew / b.Length;
            double sz = eh / b.Height;

            rect(ex, ey, ew, eh, M.Brushes.SlateGray, 1.5);

            // Stirrups along length
            if (spec.StirrupStations != null)
            {
                foreach (double x in spec.StirrupStations)
                {
                    var l = new S.Line
                    {
                        X1 = ex + x * sx,
                        X2 = ex + x * sx,
                        Y1 = ey + 5,
                        Y2 = ey + eh - 5,
                        Stroke = M.Brushes.DarkOrange,
                        StrokeThickness = 1.0,
                        Opacity = 0.75
                    };
                    c.Children.Add(l);
                }
            }

            Action<double, double, double, bool, bool, double, bool, M.Brush, double> drawBar =
                (x0Mm, x1Mm, zMm, hookL, hookR, hookLenMm, down, brush, thick) =>
                {
                    double px0 = ex + x0Mm * sx;
                    double px1 = ex + x1Mm * sx;
                    double py = ey + (b.Height - zMm) * sz;
                    var line = new S.Line { X1 = px0, X2 = px1, Y1 = py, Y2 = py, Stroke = brush, StrokeThickness = thick };
                    c.Children.Add(line);

                    double hPx = Math.Min(eh * 0.42, Math.Max(6.0, hookLenMm * sz));
                    double dy = down ? hPx : -hPx;
                    if (hookL && hookLenMm > 10.0)
                        c.Children.Add(new S.Line { X1 = px0, X2 = px0, Y1 = py, Y2 = py + dy, Stroke = brush, StrokeThickness = thick });
                    if (hookR && hookLenMm > 10.0)
                        c.Children.Add(new S.Line { X1 = px1, X2 = px1, Y1 = py, Y2 = py + dy, Stroke = brush, StrokeThickness = thick });
                };

            // Continuous bars
            double endPad = spec.CoverMm + spec.TieDiameterMm;
            drawBar(endPad, b.Length - endPad, spec.ZTopL1, spec.UseEndHooks90, spec.UseEndHooks90, spec.HookLegTopL1Mm, true, M.Brushes.RoyalBlue, 2.2);
            if (spec.TopL2Y != null && spec.TopL2Y.Length > 0)
                drawBar(endPad, b.Length - endPad, spec.ZTopL2, spec.UseEndHooks90, spec.UseEndHooks90, spec.HookLegTopL2Mm, true, M.Brushes.DeepSkyBlue, 1.8);

            drawBar(endPad, b.Length - endPad, spec.ZBotL1, spec.UseEndHooks90, spec.UseEndHooks90, spec.HookLegBotL1Mm, false, M.Brushes.SeaGreen, 2.2);
            if (spec.BotL2Y != null && spec.BotL2Y.Length > 0)
                drawBar(endPad, b.Length - endPad, spec.ZBotL2, spec.UseEndHooks90, spec.UseEndHooks90, spec.HookLegBotL2Mm, false, M.Brushes.MediumSeaGreen, 1.8);

            // Extra bars on elevation
            if (spec.EnableTopExtraLeft && spec.TopExtraLeftSeg != null)
                drawBar(spec.TopExtraLeftSeg.StartX, spec.TopExtraLeftSeg.EndX, spec.ZTopL2, spec.UseEndHooks90, false, spec.HookLegTopL2Mm, true, M.Brushes.Crimson, 2.4);
            if (spec.EnableTopExtraRight && spec.TopExtraRightSeg != null)
                drawBar(spec.TopExtraRightSeg.StartX, spec.TopExtraRightSeg.EndX, spec.ZTopL2, false, spec.UseEndHooks90, spec.HookLegTopL2Mm, true, M.Brushes.Crimson, 2.4);
            if (spec.EnableBotExtraSpan && spec.BotExtraSpanSeg != null)
                drawBar(spec.BotExtraSpanSeg.StartX, spec.BotExtraSpanSeg.EndX, spec.ZBotL2, false, false, 0, false, M.Brushes.DarkOliveGreen, 2.4);

            // Side bars on elevation
            if (spec.EnableSideBars && spec.SideBarZ != null)
            {
                foreach (double zs in spec.SideBarZ)
                {
                    double py = ey + (b.Height - zs) * sz;
                    var sl = new S.Line
                    {
                        X1 = ex + endPad * sx,
                        X2 = ex + (b.Length - endPad) * sx,
                        Y1 = py,
                        Y2 = py,
                        Stroke = M.Brushes.Purple,
                        StrokeThickness = 1.4,
                        StrokeDashArray = new M.DoubleCollection { 4, 2 }
                    };
                    c.Children.Add(sl);
                }
            }

            // Summary caption
            var cap = new C.TextBlock
            {
                Text = "Tiết diện " + b.Width.ToString("F0") + " × " + b.Height.ToString("F0") + " mm; L=" + b.Length.ToString("F0") + " mm; " + (spec.StirrupStations != null ? spec.StirrupStations.Length : 0) + " đai" + (spec.UseEndHooks90 ? " · Bẻ ke 90°" : ""),
                FontSize = 11.5,
                FontWeight = W.FontWeights.SemiBold
            };
            C.Canvas.SetLeft(cap, 24);
            C.Canvas.SetTop(cap, 370);
            c.Children.Add(cap);
        }

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                var ui = data.Application.ActiveUIDocument;
                var doc = ui.Document;
                var selected = ui.Selection.GetElementIds().Select(id => doc.GetElement(id)).ToList();
                if (selected.Count == 0)
                    selected = ui.Selection.PickObjects(ObjectType.Element, new Filter(), "Chọn các dầm chữ nhật thẳng ngang").Select(r => doc.GetElement(r)).ToList();
                if (selected.Any(e => !new Filter().AllowElement(e)))
                    throw new ArgumentException("Chỉ chọn dầm bê tông.");

                var beams = selected.Select(Read).ToList();
                var types = new FilteredElementCollector(doc)
                    .OfClass(typeof(RebarBarType))
                    .Cast<RebarBarType>()
                    .Select(t => new BarChoice { Type = t, D = Diameter(t) })
                    .Where(t => t.D > 0)
                    .OrderBy(t => t.D)
                    .ToList();
                if (types.Count == 0)
                    throw new InvalidOperationException("Project chưa có Rebar Bar Type.");

                var win = new W.Window
                {
                    Title = "AP BEAM REBAR 2.8 – TCVN 5574:2018 (BIMSpeed UX)",
                    Width = 980,
                    Height = 760,
                    MinWidth = 880,
                    MinHeight = 650,
                    WindowStartupLocation = W.WindowStartupLocation.CenterScreen
                };

                var rootGrid = new C.Grid { Margin = new W.Thickness(14) };
                rootGrid.ColumnDefinitions.Add(new C.ColumnDefinition { Width = new W.GridLength(390) });
                rootGrid.ColumnDefinitions.Add(new C.ColumnDefinition());
                win.Content = rootGrid;

                // --- LEFT COLUMN: TabControl + Action buttons ---
                var leftDock = new C.DockPanel();
                rootGrid.Children.Add(leftDock);

                var header = new C.TextBlock
                {
                    Text = "CỐT THÉP DẦM · TCVN 5574:2018",
                    FontSize = 16,
                    FontWeight = W.FontWeights.Bold,
                    Foreground = M.Brushes.MidnightBlue,
                    Margin = new W.Thickness(0, 0, 0, 8)
                };
                C.DockPanel.SetDock(header, C.Dock.Top);
                leftDock.Children.Add(header);

                var btnPanel = new C.StackPanel { Margin = new W.Thickness(0, 10, 0, 0) };
                C.DockPanel.SetDock(btnPanel, C.Dock.Bottom);
                leftDock.Children.Add(btnPanel);

                var createBtn = new C.Button
                {
                    Content = "Tạo thép vào mô hình",
                    Padding = new W.Thickness(10, 8, 10, 8),
                    FontWeight = W.FontWeights.Bold,
                    Background = M.Brushes.SeaGreen,
                    Foreground = M.Brushes.White
                };
                btnPanel.Children.Add(createBtn);

                var subBtnGrid = new C.Grid { Margin = new W.Thickness(0, 6, 0, 0) };
                subBtnGrid.ColumnDefinitions.Add(new C.ColumnDefinition());
                subBtnGrid.ColumnDefinitions.Add(new C.ColumnDefinition { Width = new W.GridLength(8) });
                subBtnGrid.ColumnDefinitions.Add(new C.ColumnDefinition());
                var refreshBtn = new C.Button { Content = "Cập nhật Preview", Padding = new W.Thickness(6) };
                var closeBtn = new C.Button { Content = "Đóng", Padding = new W.Thickness(6) };
                C.Grid.SetColumn(refreshBtn, 0);
                C.Grid.SetColumn(closeBtn, 2);
                subBtnGrid.Children.Add(refreshBtn);
                subBtnGrid.Children.Add(closeBtn);
                btnPanel.Children.Add(subBtnGrid);

                var tabs = new C.TabControl();
                leftDock.Children.Add(tabs);

                // === TAB 1: TCVN & Chung ===
                var tab1Panel = new C.StackPanel { Margin = new W.Thickness(8) };
                tabs.Items.Add(new C.TabItem
                {
                    Header = "TCVN & Chung",
                    Content = new C.ScrollViewer { Content = tab1Panel, VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto }
                });

                var concreteItems = new List<GradeChoice<ConcreteGrade>>
                {
                    new GradeChoice<ConcreteGrade> { Value = ConcreteGrade.B20, Label = "B20 (Rb=11.5, Rbt=0.90 MPa)" },
                    new GradeChoice<ConcreteGrade> { Value = ConcreteGrade.B25, Label = "B25 (Rb=14.5, Rbt=1.05 MPa)" },
                    new GradeChoice<ConcreteGrade> { Value = ConcreteGrade.B30, Label = "B30 (Rb=17.0, Rbt=1.15 MPa)" },
                    new GradeChoice<ConcreteGrade> { Value = ConcreteGrade.B35, Label = "B35 (Rb=19.5, Rbt=1.30 MPa)" },
                    new GradeChoice<ConcreteGrade> { Value = ConcreteGrade.B40, Label = "B40 (Rb=22.0, Rbt=1.40 MPa)" }
                };
                var steelItems = new List<GradeChoice<SteelGrade>>
                {
                    new GradeChoice<SteelGrade> { Value = SteelGrade.CB240T, Label = "CB240-T (Rs=210 MPa, Trơn)" },
                    new GradeChoice<SteelGrade> { Value = SteelGrade.CB300T, Label = "CB300-T (Rs=260 MPa, Trơn)" },
                    new GradeChoice<SteelGrade> { Value = SteelGrade.CB300V, Label = "CB300-V (Rs=260 MPa, Gân)" },
                    new GradeChoice<SteelGrade> { Value = SteelGrade.CB400V, Label = "CB400-V (Rs=350 MPa, Gân)" },
                    new GradeChoice<SteelGrade> { Value = SteelGrade.CB500V, Label = "CB500-V (Rs=435 MPa, Gân)" }
                };

                var cbConcrete = EnumChoice(tab1Panel, "Cấp độ bền bê tông", concreteItems, ConcreteGrade.B25);
                var cbMainSteel = EnumChoice(tab1Panel, "Mác cốt thép chủ", steelItems, SteelGrade.CB400V);
                var cbTieSteel = EnumChoice(tab1Panel, "Mác cốt thép đai", steelItems, SteelGrade.CB240T);
                var tbCover = Field(tab1Panel, "Lớp bảo vệ tới mặt ngoài đai c (mm)", "25");

                SectionHeader(tab1Panel, "Thông số neo & nối tự tính (TCVN 5574:2018)");
                var tcvnSummaryBox = new C.TextBlock
                {
                    TextWrapping = W.TextWrapping.Wrap,
                    FontFamily = new M.FontFamily("Consolas"),
                    FontSize = 11.5
                };
                tab1Panel.Children.Add(new C.Border
                {
                    BorderBrush = M.Brushes.LightSteelBlue,
                    BorderThickness = new W.Thickness(1),
                    Background = M.Brushes.AliceBlue,
                    Padding = new W.Thickness(8),
                    Margin = new W.Thickness(0, 4, 0, 6),
                    Child = tcvnSummaryBox
                });

                // === TAB 2: Thép chủ & Tăng cường ===
                var tab2Panel = new C.StackPanel { Margin = new W.Thickness(8) };
                tabs.Items.Add(new C.TabItem
                {
                    Header = "Thép chủ & Tăng cường",
                    Content = new C.ScrollViewer { Content = tab2Panel, VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto }
                });

                SectionHeader(tab2Panel, "Thép chủ chạy suốt");
                var cbTopL1 = Choice(tab2Panel, "Thép trên Lớp 1", types, 20);
                var tbTopL1Count = Field(tab2Panel, "Số thanh trên Lớp 1 (2–20)", "3");
                var cbTopL2 = Choice(tab2Panel, "Thép trên Lớp 2", types, 20);
                var tbTopL2Count = Field(tab2Panel, "Số thanh trên Lớp 2 (0 hoặc 2–20)", "0");

                var cbBotL1 = Choice(tab2Panel, "Thép dưới Lớp 1", types, 20);
                var tbBotL1Count = Field(tab2Panel, "Số thanh dưới Lớp 1 (2–20)", "3");
                var cbBotL2 = Choice(tab2Panel, "Thép dưới Lớp 2", types, 20);
                var tbBotL2Count = Field(tab2Panel, "Số thanh dưới Lớp 2 (0 hoặc 2–20)", "0");

                var chkHooks = new C.CheckBox { Content = "Bẻ ke 90° hai đầu thép chủ (tự chặn theo chiều cao dầm)", IsChecked = true, Margin = new W.Thickness(0, 10, 0, 4) };
                tab2Panel.Children.Add(chkHooks);

                SectionHeader(tab2Panel, "Thép tăng cường gối & nhịp (Lớp 2)");
                var chkTopExtraL = new C.CheckBox { Content = "Tăng cường gối trái (Trên L2)", IsChecked = false, Margin = new W.Thickness(0, 4, 0, 2) };
                tab2Panel.Children.Add(chkTopExtraL);
                var chkTopExtraR = new C.CheckBox { Content = "Tăng cường gối phải (Trên L2)", IsChecked = false, Margin = new W.Thickness(0, 2, 0, 4) };
                tab2Panel.Children.Add(chkTopExtraR);
                var cbTopExtra = Choice(tab2Panel, "Đường kính tăng cường gối", types, 20);
                var tbTopExtraLCount = Field(tab2Panel, "Số thanh tăng cường gối trái (2–20)", "2");
                var tbTopExtraRCount = Field(tab2Panel, "Số thanh tăng cường gối phải (2–20)", "2");
                var tbSupportExtraRatio = Field(tab2Panel, "Chiều dài cắt gối / L thông thủy (vd 0.25 hoặc 0.33)", "0.25");

                var chkBotExtraSpan = new C.CheckBox { Content = "Tăng cường nhịp (Dưới L2)", IsChecked = false, Margin = new W.Thickness(0, 8, 0, 4) };
                tab2Panel.Children.Add(chkBotExtraSpan);
                var cbBotExtra = Choice(tab2Panel, "Đường kính tăng cường nhịp", types, 20);
                var tbBotExtraCount = Field(tab2Panel, "Số thanh tăng cường nhịp (2–20)", "2");
                var tbSpanCutoffRatio = Field(tab2Panel, "Đoạn cắt cách mép gối / L thông thủy (mặc định 0.15)", "0.15");

                SectionHeader(tab2Panel, "Thép giá hai bên sườn (h >= 700 mm)");
                var chkSideBars = new C.CheckBox { Content = "Bố trí thép giá hai bên sườn (bước đứng <= 400 mm)", IsChecked = beams.Any(b => BeamTcvn5574.RequiresSideBars(b.Height)), Margin = new W.Thickness(0, 4, 0, 4) };
                tab2Panel.Children.Add(chkSideBars);
                var cbSideBar = Choice(tab2Panel, "Đường kính thép giá (>= D12)", types, 12);

                // === TAB 3: Thép đai ===
                var tab3Panel = new C.StackPanel { Margin = new W.Thickness(8) };
                tabs.Items.Add(new C.TabItem
                {
                    Header = "Thép đai",
                    Content = new C.ScrollViewer { Content = tab3Panel, VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto }
                });

                var cbTie = Choice(tab3Panel, "Đường kính thép đai", types, 8);
                var tbA1 = Field(tab3Panel, "Bước đai vùng gối a1 (mm)", "100");
                var tbA2 = Field(tab3Panel, "Bước đai vùng nhịp a2 (mm)", "200");
                var tbZoneRatio = Field(tab3Panel, "Tỷ lệ mỗi vùng gối / L thông thủy", "0.25");
                var tbOffset = Field(tab3Panel, "Đai đầu cách mép gối (mm)", "50");

                SectionHeader(tab3Panel, "Ngưỡng bước đai TCVN 5574:2018");
                var stirrupLimitBox = new C.TextBlock
                {
                    TextWrapping = W.TextWrapping.Wrap,
                    FontFamily = new M.FontFamily("Consolas"),
                    FontSize = 11.5
                };
                tab3Panel.Children.Add(new C.Border
                {
                    BorderBrush = M.Brushes.BurlyWood,
                    BorderThickness = new W.Thickness(1),
                    Background = M.Brushes.FloralWhite,
                    Padding = new W.Thickness(8),
                    Margin = new W.Thickness(0, 4, 0, 6),
                    Child = stirrupLimitBox
                });

                // --- RIGHT COLUMN: Live Preview 2D + TCVN Diagnostics ---
                var rightDock = new C.DockPanel { Margin = new W.Thickness(14, 0, 0, 0) };
                C.Grid.SetColumn(rightDock, 1);
                rootGrid.Children.Add(rightDock);

                var topBar = new C.StackPanel { Margin = new W.Thickness(0, 0, 0, 8) };
                C.DockPanel.SetDock(topBar, C.Dock.Top);
                rightDock.Children.Add(topBar);

                topBar.Children.Add(new C.TextBlock { Text = "Nhịp dầm đang xem preview (" + beams.Count + " dầm được chọn)", FontWeight = W.FontWeights.Bold });
                var pickBeam = new C.ComboBox
                {
                    ItemsSource = beams.Select(b => "ID " + b.Host.Id.ToString() + " — " + b.Width.ToString("F0") + "×" + b.Height.ToString("F0") + " mm (L=" + b.Length.ToString("F0") + " mm)").ToList(),
                    SelectedIndex = 0,
                    Margin = new W.Thickness(0, 4, 0, 0)
                };
                topBar.Children.Add(pickBeam);

                var canvasBorder = new C.Border
                {
                    BorderBrush = M.Brushes.LightGray,
                    BorderThickness = new W.Thickness(1),
                    Background = M.Brushes.White,
                    HorizontalAlignment = W.HorizontalAlignment.Left
                };
                var canvas = new C.Canvas { Width = 510, Height = 398, Background = M.Brushes.White };
                canvasBorder.Child = canvas;
                C.DockPanel.SetDock(canvasBorder, C.Dock.Top);
                rightDock.Children.Add(canvasBorder);

                var statusText = new C.TextBlock { TextWrapping = W.TextWrapping.Wrap, FontSize = 12 };
                var statusBorder = new C.Border
                {
                    BorderThickness = new W.Thickness(1),
                    Padding = new W.Thickness(10),
                    Margin = new W.Thickness(0, 10, 0, 0),
                    Child = new C.ScrollViewer { Content = statusText, VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto }
                };
                rightDock.Children.Add(statusBorder);

                List<BeamRebarSpec> latestValidSpecs = null;

                Action refresh = () =>
                {
                    latestValidSpecs = null;
                    createBtn.IsEnabled = false;
                    try
                    {
                        var concrete = ((GradeChoice<ConcreteGrade>)cbConcrete.SelectedItem).Value;
                        var mainSteel = ((GradeChoice<SteelGrade>)cbMainSteel.SelectedItem).Value;
                        var tieSteel = ((GradeChoice<SteelGrade>)cbTieSteel.SelectedItem).Value;

                        var topL1Bar = (BarChoice)cbTopL1.SelectedItem;
                        var topL2Bar = (BarChoice)cbTopL2.SelectedItem;
                        var botL1Bar = (BarChoice)cbBotL1.SelectedItem;
                        var botL2Bar = (BarChoice)cbBotL2.SelectedItem;
                        var topExtraBar = (BarChoice)cbTopExtra.SelectedItem;
                        var botExtraBar = (BarChoice)cbBotExtra.SelectedItem;
                        var sideBar = (BarChoice)cbSideBar.SelectedItem;
                        var tieBar = (BarChoice)cbTie.SelectedItem;

                        double cover = Val(tbCover, "Lớp bảo vệ");
                        int nTopL1 = CountRequired(tbTopL1Count, "Số thanh trên L1");
                        int nTopL2 = CountOptional(tbTopL2Count, "Số thanh trên L2");
                        int nBotL1 = CountRequired(tbBotL1Count, "Số thanh dưới L1");
                        int nBotL2 = CountOptional(tbBotL2Count, "Số thanh dưới L2");

                        bool useHooks = chkHooks.IsChecked == true;
                        bool enTopExtraL = chkTopExtraL.IsChecked == true;
                        bool enTopExtraR = chkTopExtraR.IsChecked == true;
                        int nTopExtraL = enTopExtraL ? CountRequired(tbTopExtraLCount, "Tăng cường gối trái") : 0;
                        int nTopExtraR = enTopExtraR ? CountRequired(tbTopExtraRCount, "Tăng cường gối phải") : 0;
                        double supExtraRatio = (enTopExtraL || enTopExtraR) ? Val(tbSupportExtraRatio, "Tỷ lệ cắt gối") : 0.25;

                        bool enBotExtra = chkBotExtraSpan.IsChecked == true;
                        int nBotExtra = enBotExtra ? CountRequired(tbBotExtraCount, "Tăng cường nhịp") : 0;
                        double spanCutoffRatio = enBotExtra ? Val(tbSpanCutoffRatio, "Tỷ lệ cắt nhịp") : 0.15;

                        bool enSide = chkSideBars.IsChecked == true;

                        double a1 = Val(tbA1, "Bước đai gối a1");
                        double a2 = Val(tbA2, "Bước đai nhịp a2");
                        double zoneRatio = Val(tbZoneRatio, "Tỷ lệ vùng gối");
                        double offset = Val(tbOffset, "Đai đầu");

                        // Update TCVN live info box (Tab 1) & Stirrup limits (Tab 3) for selected beam
                        BeamGeometry activeBeam = beams[Math.Max(0, pickBeam.SelectedIndex)];
                        double dRef = Math.Max(topL1Bar.D, botL1Bar.D);
                        double l0 = BeamTcvn5574.BaseAnchorageLength(dRef, concrete, mainSteel);
                        double lanT = BeamTcvn5574.AnchorageLength(dRef, concrete, mainSteel, true);
                        double lanC = BeamTcvn5574.AnchorageLength(dRef, concrete, mainSteel, false);
                        double llapT = BeamTcvn5574.LapLength(dRef, concrete, mainSteel, true);
                        double llapC = BeamTcvn5574.LapLength(dRef, concrete, mainSteel, false);
                        double dMin = BeamTcvn5574.MinBendDiameter(dRef, mainSteel);
                        double maxHookSafe = BeamRules.ComputeSafeHookLegMm(activeBeam.Height, cover, tieBar.D, dRef);

                        tcvnSummaryBox.Text =
                            "Theo d_max = D" + dRef.ToString("F0") + " (" + BeamTcvn5574.GetSteelDisplayName(mainSteel) + " / " + concrete + "):\n" +
                            "  L0,an        = " + l0.ToString("F0") + " mm\n" +
                            "  Lan (kéo/nén)= " + lanT.ToString("F0") + " / " + lanC.ToString("F0") + " mm\n" +
                            "  Llap(kéo/nén)= " + llapT.ToString("F0") + " / " + llapC.ToString("F0") + " mm\n" +
                            "  D_min uốn    = " + dMin.ToString("F0") + " mm\n" +
                            "  Bẻ ke 90° max= " + maxHookSafe.ToString("F0") + " mm (h=" + activeBeam.Height.ToString("F0") + ")";

                        double sMaxSup = BeamTcvn5574.MaxStirrupSpacingSupport(activeBeam.Height);
                        double sMaxSpan = BeamTcvn5574.MaxStirrupSpacingSpan(activeBeam.Height);
                        stirrupLimitBox.Text =
                            "Dầm đang xem: h = " + activeBeam.Height.ToString("F0") + " mm\n" +
                            "  s_gối,max  = " + sMaxSup.ToString("F0") + " mm (a1 hiện tại: " + a1.ToString("F0") + " mm)\n" +
                            "  s_nhịp,max = " + sMaxSpan.ToString("F0") + " mm (a2 hiện tại: " + a2.ToString("F0") + " mm)\n" +
                            "  Đai tối thiểu: " + (activeBeam.Height > 800.0 ? ">= D8 (h > 800)" : ">= D6");

                        var allErrors = new List<string>();
                        var allWarnings = new List<string>();
                        var specs = new List<BeamRebarSpec>();

                        foreach (BeamGeometry b in beams)
                        {
                            string prefix = beams.Count > 1 ? ("[ID " + b.Host.Id + "] ") : "";
                            var checkIn = new DetailingCheckInput
                            {
                                BeamWidthMm = b.Width,
                                BeamHeightMm = b.Height,
                                BeamLengthMm = b.Length,
                                Concrete = concrete,
                                MainSteel = mainSteel,
                                StirrupSteel = tieSteel,
                                CoverMm = cover,
                                TieDiameterMm = tieBar.D,
                                TopL1DiameterMm = topL1Bar.D,
                                TopL1Count = nTopL1,
                                TopL2DiameterMm = topL2Bar.D,
                                TopL2Count = nTopL2,
                                BotL1DiameterMm = botL1Bar.D,
                                BotL1Count = nBotL1,
                                BotL2DiameterMm = botL2Bar.D,
                                BotL2Count = nBotL2,
                                StirrupSpacingSupportMm = a1,
                                StirrupSpacingSpanMm = a2,
                                SupportZoneRatio = zoneRatio,
                                FirstStirrupOffsetMm = offset,
                                UseEndHooks90 = useHooks,
                                EnableSideBars = enSide,
                                SideBarDiameterMm = sideBar.D,
                                EnableTopExtraLeft = enTopExtraL,
                                EnableTopExtraRight = enTopExtraR,
                                TopExtraLeftCount = nTopExtraL,
                                TopExtraRightCount = nTopExtraR,
                                TopExtraDiameterMm = topExtraBar.D,
                                SupportExtraRatio = supExtraRatio,
                                EnableBotExtraSpan = enBotExtra,
                                BotExtraSpanCount = nBotExtra,
                                BotExtraDiameterMm = botExtraBar.D,
                                SpanExtraCutoffRatio = spanCutoffRatio
                            };

                            TcvnValidationResult valRes = BeamTcvn5574.ValidateDetailing(checkIn);
                            foreach (string err in valRes.Errors) allErrors.Add(prefix + err);
                            foreach (string warn in valRes.Warnings) allWarnings.Add(prefix + warn);

                            if (!valRes.IsValid) continue;

                            bool hasTopExtra = enTopExtraL || enTopExtraR;
                            double effTopL2D = nTopL2 > 0 ? topL2Bar.D : (hasTopExtra ? topExtraBar.D : topL1Bar.D);
                            double effBotL2D = nBotL2 > 0 ? botL2Bar.D : (enBotExtra ? botExtraBar.D : botL1Bar.D);

                            LongitudinalPlan layers = BeamRules.ComputeLongitudinalLayers(
                                b.Width, b.Height, cover, tieBar.D,
                                topL1Bar.D, nTopL1, effTopL2D, nTopL2,
                                botL1Bar.D, nBotL1, effBotL2D, nBotL2,
                                hasTopExtra, enBotExtra);

                            double zoneLen = b.Length * zoneRatio;
                            double[] stations = BeamRules.Stations(b.Length, offset, zoneLen, zoneLen, a1, a2);

                            double desiredHookTopL1 = Math.Max(12.0 * topL1Bar.D, 150.0);
                            double desiredHookTopL2 = Math.Max(12.0 * effTopL2D, 150.0);
                            double desiredHookBotL1 = Math.Max(12.0 * botL1Bar.D, 150.0);
                            double desiredHookBotL2 = Math.Max(12.0 * effBotL2D, 150.0);

                            double hookTopL1 = useHooks ? BeamRules.ComputeSafeHookLegMm(b.Height, cover, tieBar.D, topL1Bar.D, desiredHookTopL1) : 0;
                            double hookBotL1 = useHooks ? BeamRules.ComputeSafeHookLegMm(b.Height, cover, tieBar.D, botL1Bar.D, desiredHookBotL1) : 0;
                            double hookTopL2 = useHooks ? Math.Min(BeamRules.ComputeSafeHookLegMm(b.Height, cover, tieBar.D, effTopL2D, desiredHookTopL2), Math.Max(0, layers.ZTopL2 - (cover + tieBar.D + effTopL2D / 2.0))) : 0;
                            double hookBotL2 = useHooks ? Math.Min(BeamRules.ComputeSafeHookLegMm(b.Height, cover, tieBar.D, effBotL2D, desiredHookBotL2), Math.Max(0, (b.Height - cover - tieBar.D - effBotL2D / 2.0) - layers.ZBotL2)) : 0;

                            specs.Add(new BeamRebarSpec
                            {
                                Beam = b,
                                CoverMm = cover,
                                TieDiameterMm = tieBar.D,
                                TopL1Type = topL1Bar.Type,
                                TopL1D = topL1Bar.D,
                                TopL1Y = layers.TopL1Y,
                                ZTopL1 = layers.ZTopL1,
                                TopL2Type = topL2Bar.Type,
                                TopL2D = topL2Bar.D,
                                TopL2Y = layers.TopL2Y,
                                ZTopL2 = layers.ZTopL2,
                                BotL1Type = botL1Bar.Type,
                                BotL1D = botL1Bar.D,
                                BotL1Y = layers.BotL1Y,
                                ZBotL1 = layers.ZBotL1,
                                BotL2Type = botL2Bar.Type,
                                BotL2D = botL2Bar.D,
                                BotL2Y = layers.BotL2Y,
                                ZBotL2 = layers.ZBotL2,
                                UseEndHooks90 = useHooks,
                                HookLegTopL1Mm = hookTopL1,
                                HookLegTopL2Mm = hookTopL2,
                                HookLegBotL1Mm = hookBotL1,
                                HookLegBotL2Mm = hookBotL2,
                                EnableTopExtraLeft = enTopExtraL,
                                EnableTopExtraRight = enTopExtraR,
                                TopExtraType = topExtraBar.Type,
                                TopExtraD = topExtraBar.D,
                                TopExtraLeftY = enTopExtraL ? BeamRules.ExtraBarYPositions(b.Width, cover, tieBar.D, topExtraBar.D, nTopExtraL, nTopL2, true) : new double[0],
                                TopExtraLeftSeg = enTopExtraL ? BeamRules.SupportExtraLeftSegment(b.Length, cover, tieBar.D, supExtraRatio) : null,
                                TopExtraRightY = enTopExtraR ? BeamRules.ExtraBarYPositions(b.Width, cover, tieBar.D, topExtraBar.D, nTopExtraR, nTopL2, true) : new double[0],
                                TopExtraRightSeg = enTopExtraR ? BeamRules.SupportExtraRightSegment(b.Length, cover, tieBar.D, supExtraRatio) : null,
                                EnableBotExtraSpan = enBotExtra,
                                BotExtraType = botExtraBar.Type,
                                BotExtraD = botExtraBar.D,
                                BotExtraSpanY = enBotExtra ? BeamRules.ExtraBarYPositions(b.Width, cover, tieBar.D, botExtraBar.D, nBotExtra, nBotL2, false) : new double[0],
                                BotExtraSpanSeg = enBotExtra ? BeamRules.SpanExtraSegment(b.Length, spanCutoffRatio) : null,
                                EnableSideBars = enSide,
                                SideBarType = sideBar.Type,
                                SideBarD = sideBar.D,
                                SideBarZ = enSide ? BeamRules.SideBarZPositions(layers.ZBotL1, layers.ZTopL1, 400.0) : new double[0],
                                StirrupType = tieBar.Type,
                                StirrupStations = stations,
                                SupportZoneLeftMm = zoneLen,
                                SupportZoneRightMm = zoneLen
                            });
                        }

                        if (allErrors.Count > 0)
                        {
                            canvas.Children.Clear();
                            statusBorder.BorderBrush = M.Brushes.Firebrick;
                            statusBorder.Background = M.Brushes.MistyRose;
                            statusText.Foreground = M.Brushes.DarkRed;
                            statusText.Text = "VI PHẠM CỨNG (đã khóa nút Tạo thép):\n• " + string.Join("\n• ", allErrors);
                            return;
                        }

                        latestValidSpecs = specs;
                        createBtn.IsEnabled = true;
                        int idx = Math.Max(0, Math.Min(pickBeam.SelectedIndex, specs.Count - 1));
                        Paint(canvas, specs[idx]);

                        int totalStirrups = specs.Sum(p => p.StirrupStations.Length);
                        if (allWarnings.Count > 0)
                        {
                            statusBorder.BorderBrush = M.Brushes.DarkGoldenrod;
                            statusBorder.Background = M.Brushes.LemonChiffon;
                            statusText.Foreground = M.Brushes.DarkGoldenrod;
                            statusText.Text = "CẢNH BÁO CẤU TẠO TCVN 5574:2018 (" + specs.Count + " dầm, " + totalStirrups + " vị trí đai — vẫn có thể tạo thép):\n• " + string.Join("\n• ", allWarnings);
                        }
                        else
                        {
                            statusBorder.BorderBrush = M.Brushes.SeaGreen;
                            statusBorder.Background = M.Brushes.Honeydew;
                            statusText.Foreground = M.Brushes.DarkGreen;
                            statusText.Text = "ĐẠT TCVN 5574:2018: " + specs.Count + " dầm sẵn sàng dựng thép Native (" + totalStirrups + " vị trí đai; Safe Rerun theo tag " + BeamRebarBuilder.TagPrefix + ").";
                        }
                    }
                    catch (Exception ex)
                    {
                        canvas.Children.Clear();
                        statusBorder.BorderBrush = M.Brushes.Firebrick;
                        statusBorder.Background = M.Brushes.MistyRose;
                        statusText.Foreground = M.Brushes.DarkRed;
                        statusText.Text = "LỖI DỮ LIỆU:\n" + ex.Message;
                    }
                };

                createBtn.Click += (s, e) =>
                {
                    if (latestValidSpecs == null || latestValidSpecs.Count == 0) return;
                    try
                    {
                        BeamBuildSummary res = BeamRebarBuilder.BuildAll(doc, latestValidSpecs);
                        var sb = new StringBuilder();
                        sb.AppendLine("Đã tạo cốt thép Native Revit thành công!");
                        sb.AppendLine("• Số dầm xử lý: " + res.BeamsProcessed);
                        sb.AppendLine("• Bộ thép AP_BEAM_V28 cũ đã xóa (Safe Rerun): " + res.DeletedOldRebars);
                        sb.AppendLine("• Tổng số bộ thép (Rebar sets) vừa tạo: " + res.CreatedRebarSets);
                        if (res.Notes.Count > 0)
                        {
                            sb.AppendLine();
                            sb.AppendLine("Ghi chú:");
                            foreach (string note in res.Notes) sb.AppendLine("• " + note);
                        }
                        TaskDialog.Show("AP Beam Rebar 2.8", sb.ToString());
                        win.Close();
                    }
                    catch (Exception ex)
                    {
                        TaskDialog.Show("AP Beam Rebar 2.8 - Lỗi tạo thép", ex.Message);
                    }
                };

                refreshBtn.Click += (s, e) => refresh();
                closeBtn.Click += (s, e) => win.Close();
                pickBeam.SelectionChanged += (s, e) => refresh();

                foreach (var tb in new[] { tbCover, tbTopL1Count, tbTopL2Count, tbBotL1Count, tbBotL2Count, tbTopExtraLCount, tbTopExtraRCount, tbSupportExtraRatio, tbBotExtraCount, tbSpanCutoffRatio, tbA1, tbA2, tbZoneRatio, tbOffset })
                    tb.TextChanged += (s, e) => refresh();

                foreach (var cb in new[] { cbConcrete, cbMainSteel, cbTieSteel, cbTopL1, cbTopL2, cbBotL1, cbBotL2, cbTopExtra, cbBotExtra, cbSideBar, cbTie })
                    cb.SelectionChanged += (s, e) => refresh();

                foreach (var chk in new[] { chkHooks, chkTopExtraL, chkTopExtraR, chkBotExtraSpan, chkSideBars })
                {
                    chk.Checked += (s, e) => refresh();
                    chk.Unchecked += (s, e) => refresh();
                }

                refresh();
                win.ShowDialog();
                return Result.Succeeded;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return Result.Cancelled;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }
        }
    }
}
