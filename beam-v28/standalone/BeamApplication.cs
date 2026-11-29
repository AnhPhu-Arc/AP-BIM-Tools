using System;
using System.Linq;
using Autodesk.Revit.UI;
using System.Windows;
using System.Windows.Media;

namespace APBeamV28
{
    public sealed class BeamApplication : IExternalApplication
    {
        const string Tab = "AP-STR";
        const string Panel = "AP Beam Rebar";
        public Result OnStartup(UIControlledApplication app)
        {
            try
            {
                // Same tab as Full, but independent panel and command ID.
                // Late-sorting manifest avoids creating the tab before the Full add-in.
                try { app.CreateRibbonTab(Tab); }
                catch (Autodesk.Revit.Exceptions.ArgumentException) { app.GetRibbonPanels(Tab); }
                var panel = app.GetRibbonPanels(Tab).FirstOrDefault(p => p.Name == Panel)
                    ?? app.CreateRibbonPanel(Tab, Panel);
                if (panel.GetItems().Any(i => i.Name == "APBeamStandalone")) return Result.Succeeded;
                var data = new PushButtonData("APBeamStandalone", "Thép\ndầm",
                    typeof(BeamApplication).Assembly.Location, typeof(NativeBeamCommand).FullName);
                data.ToolTip = "AP BEAM REBAR standalone – tạo Native Rebar (1.1.0)";
                data.LongDescription = "Bố trí thép dọc, gia cường, đai và mặt cắt. Cần nghiệm thu cấu tạo trước khi phát hành.";
                data.LargeImage = Icon(32);
                data.Image = Icon(16);
                panel.AddItem(data);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                TaskDialog.Show("AP Beam Rebar", "Không thể khởi tạo Ribbon: " + ex.Message);
                return Result.Failed;
            }
        }
        public Result OnShutdown(UIControlledApplication app) { return Result.Succeeded; }

        private static DrawingImage Icon(int size)
        {
            var group = new DrawingGroup();
            using (var dc = group.Open())
            {
                dc.PushTransform(new ScaleTransform(size / 32.0, size / 32.0));
                dc.DrawRectangle(Brushes.Transparent, null, new Rect(0,0,32,32));
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(41,63,86)),
                    new Pen(Brushes.LightSteelBlue,1), new Rect(2,7,28,18),2,2);
                for (int x=6; x<29; x+=5)
                    dc.DrawLine(new Pen(Brushes.Goldenrod,1.2),new Point(x,10),new Point(x,22));
                dc.DrawLine(new Pen(Brushes.DeepSkyBlue,2.4),new Point(4,10),new Point(28,10));
                dc.DrawLine(new Pen(Brushes.MediumSeaGreen,2.4),new Point(4,22),new Point(28,22));
                dc.Pop();
            }
            group.Freeze();
            var image=new DrawingImage(group); image.Freeze(); return image;
        }
    }
}
