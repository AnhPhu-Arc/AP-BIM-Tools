using System;
using System.Linq;

namespace APBeamV28
{
    internal class Program
    {
        private static int _passed = 0;

        static void Check(bool ok, string msg)
        {
            if (!ok) throw new Exception("FAIL: " + msg);
            _passed++;
        }

        static bool Near(double actual, double expected, double tol)
        {
            return Math.Abs(actual - expected) <= tol;
        }

        static void Main()
        {
            // === Original 6 DEV01 geometry regression checks (unchanged) ===
            var x = BeamRules.Row(200, 25, 8, 20, 3, true);
            Check(x.SequenceEqual(new double[] { 43, 100, 157 }), "Dầm 770643: tim thép");

            bool rejected = false;
            try { BeamRules.Row(200, 25, 8, 20, 4, true); } catch (ArgumentException) { rejected = true; }
            Check(rejected, "4D20 phải bị chặn");

            var st = BeamRules.Stations(6600, 50, 1650, 1650, 100, 200);
            Check(st.First() == 50 && st.Last() == 6550, "Mép đai");
            Check(st.Zip(st.Skip(1), (a, b) => b - a).All(d => d > 0 && d <= 200.001), "Bước và không trùng");
            Check(st.Zip(st.Skip(1), (a, b) => new { a, b }).Where(pair => pair.b <= 1650 || pair.a >= 4950).All(pair => pair.b - pair.a <= 100.001), "Vùng gối");

            rejected = false;
            try { BeamRules.Stations(1000, 50, 600, 600, 100, 200); } catch (ArgumentException) { rejected = true; }
            Check(rejected, "Phân vùng giao nhau phải bị chặn");

            // === New DEV02 TCVN 5574:2018 & multi-layer geometry checks ===
            // 7. BaseAnchorageLength (B25 + CB400-V + d=20 -> 350*20 / (4*2.5*1.0*1.05) = 666.6667 mm; d=36 uses eta2=0.9)
            double l0_20 = BeamTcvn5574.BaseAnchorageLength(20, ConcreteGrade.B25, SteelGrade.CB400V);
            double l0_36 = BeamTcvn5574.BaseAnchorageLength(36, ConcreteGrade.B25, SteelGrade.CB400V);
            Check(Near(l0_20, 666.6667, 0.05) && Near(l0_36, (350.0 * 36.0) / (4.0 * 2.5 * 0.9 * 1.05), 0.05), "TCVN BaseAnchorageLength (eta2=1.0 & 0.9)");

            // 8. AnchorageLength tension vs compression + lower bound floor
            double lanT = BeamTcvn5574.AnchorageLength(20, ConcreteGrade.B25, SteelGrade.CB400V, true);
            double lanC = BeamTcvn5574.AnchorageLength(20, ConcreteGrade.B25, SteelGrade.CB400V, false);
            double lanSmallFloor = BeamTcvn5574.AnchorageLength(8, ConcreteGrade.B40, SteelGrade.CB240T, false);
            Check(Near(lanT, 666.6667, 0.05) && Near(lanC, 500.0, 0.05) && lanSmallFloor >= 200.0, "TCVN AnchorageLength kéo/nén & chặn dưới 200 mm");

            // 9. LapLength tension (1.2*L0) vs compression (0.9*L0) + lower bound floor 250 mm
            double llapT = BeamTcvn5574.LapLength(20, ConcreteGrade.B25, SteelGrade.CB400V, true);
            double llapC = BeamTcvn5574.LapLength(20, ConcreteGrade.B25, SteelGrade.CB400V, false);
            double llapFloor = BeamTcvn5574.LapLength(8, ConcreteGrade.B40, SteelGrade.CB240T, false);
            Check(Near(llapT, 800.0, 0.05) && Near(llapC, 600.0, 0.05) && llapFloor >= 250.0, "TCVN LapLength kéo/nén & chặn dưới 250 mm");

            // 10. MinBendDiameter (smooth & ribbed, d<20 & d>=20)
            Check(
                Near(BeamTcvn5574.MinBendDiameter(16, SteelGrade.CB240T), 40.0, 0.01) &&
                Near(BeamTcvn5574.MinBendDiameter(20, SteelGrade.CB300T), 80.0, 0.01) &&
                Near(BeamTcvn5574.MinBendDiameter(18, SteelGrade.CB400V), 90.0, 0.01) &&
                Near(BeamTcvn5574.MinBendDiameter(22, SteelGrade.CB500V), 176.0, 0.01),
                "TCVN MinBendDiameter thép trơn & thép gân");

            // 11. MaxStirrupSpacingSupport & MaxStirrupSpacingSpan
            Check(
                Near(BeamTcvn5574.MaxStirrupSpacingSupport(400), 150.0, 0.01) &&
                Near(BeamTcvn5574.MaxStirrupSpacingSupport(280), 140.0, 0.01) &&
                Near(BeamTcvn5574.MaxStirrupSpacingSupport(600), 200.0, 0.01) &&
                Near(BeamTcvn5574.MaxStirrupSpacingSupport(1200), 300.0, 0.01) &&
                Near(BeamTcvn5574.MaxStirrupSpacingSpan(500), 375.0, 0.01) &&
                Near(BeamTcvn5574.MaxStirrupSpacingSpan(800), 500.0, 0.01),
                "TCVN MaxStirrupSpacingSupport & Span");

            // 12. RequiresSideBars (h >= 700 mm)
            Check(!BeamTcvn5574.RequiresSideBars(650) && BeamTcvn5574.RequiresSideBars(700) && BeamTcvn5574.RequiresSideBars(900), "TCVN RequiresSideBars h >= 700 mm");

            // 13. ComputeSafeHookLegMm ceiling h - 2*(c + t) - d & requested clamp
            double maxHook = BeamRules.ComputeSafeHookLegMm(400, 25, 8, 20); // 400 - 66 - 20 = 314
            double clampedHook = BeamRules.ComputeSafeHookLegMm(400, 25, 8, 20, 450);
            double fitHook = BeamRules.ComputeSafeHookLegMm(600, 25, 8, 20, 250);
            Check(Near(maxHook, 314.0, 0.01) && Near(clampedHook, 314.0, 0.01) && Near(fitHook, 250.0, 0.01), "ComputeSafeHookLegMm không vượt h - 2(c+t) - d");

            // 14. Layer 2 vertical coordinates, clear spacing & height collision check
            var layers = BeamRules.ComputeLongitudinalLayers(300, 500, 25, 8, 20, 3, 20, 2, 20, 3, 20, 2, false, false);
            // ZTopL1 = 500 - 25 - 8 - 10 = 457; ZTopL2 = 457 - 10 - 30 - 10 = 407; ZBotL1 = 43; ZBotL2 = 43 + 10 + 25 + 10 = 88
            Check(Near(layers.ZTopL1, 457.0, 0.01) && Near(layers.ZTopL2, 407.0, 0.01) && Near(layers.ZBotL1, 43.0, 0.01) && Near(layers.ZBotL2, 88.0, 0.01), "Tọa độ đứng Layer 1 & Layer 2 đúng TCVN");

            rejected = false;
            try { BeamRules.ComputeLongitudinalLayers(300, 200, 25, 8, 20, 3, 20, 2, 20, 3, 20, 2, false, false); } catch (ArgumentException) { rejected = true; }
            Check(rejected, "Dầm thấp va chạm Layer 2 trên/dưới phải bị chặn");

            // 15. Extra segments, Side bar Z spacing <= 400 mm, and 3-zone stirrup grouping
            var leftSeg = BeamRules.SupportExtraLeftSegment(6000, 25, 8, 0.25);
            var rightSeg = BeamRules.SupportExtraRightSegment(6000, 25, 8, 0.25);
            var spanSeg = BeamRules.SpanExtraSegment(6000, 0.15);
            var sideZs = BeamRules.SideBarZPositions(43, 957, 400.0); // span=914 -> 3 intervals -> 2 rows, step=304.67 <= 400
            var groups = BeamRules.GroupStirrupZones(st, 1650, 6600 - 1650);
            Check(
                Near(leftSeg.EndX, 1500.0, 0.01) &&
                Near(rightSeg.StartX, 4500.0, 0.01) &&
                Near(spanSeg.StartX, 900.0, 0.01) && Near(spanSeg.EndX, 5100.0, 0.01) &&
                sideZs.Length == 2 && (sideZs[1] - sideZs[0]) <= 400.001 &&
                groups.Length == 3 && groups.Sum(g => g.Stations.Length) == st.Length,
                "Thép tăng cường gối/nhịp, thép giá <= 400 mm & gom 3 vùng đai");

            // 16. ValidateDetailing distinguishes warnings vs hard errors
            var warnCase = BeamTcvn5574.ValidateDetailing(new DetailingCheckInput
            {
                BeamWidthMm = 300,
                BeamHeightMm = 750,
                BeamLengthMm = 6000,
                Concrete = ConcreteGrade.B25,
                MainSteel = SteelGrade.CB400V,
                StirrupSteel = SteelGrade.CB240T,
                CoverMm = 25,
                TieDiameterMm = 8,
                TopL1DiameterMm = 20,
                TopL1Count = 3,
                BotL1DiameterMm = 20,
                BotL1Count = 3,
                StirrupSpacingSupportMm = 300, // > 750/3 = 250 -> Warning
                StirrupSpacingSpanMm = 200,
                SupportZoneRatio = 0.25,
                FirstStirrupOffsetMm = 50,
                UseEndHooks90 = true,
                EnableSideBars = false // h=750 >= 700 -> Warning
            });
            var errCase = BeamTcvn5574.ValidateDetailing(new DetailingCheckInput
            {
                BeamWidthMm = 200,
                BeamHeightMm = 400,
                BeamLengthMm = 5000,
                Concrete = ConcreteGrade.B25,
                MainSteel = SteelGrade.CB400V,
                StirrupSteel = SteelGrade.CB240T,
                CoverMm = 25,
                TieDiameterMm = 4, // < 6 mm -> Error
                TopL1DiameterMm = 20,
                TopL1Count = 3,
                BotL1DiameterMm = 20,
                BotL1Count = 3,
                StirrupSpacingSupportMm = 100,
                StirrupSpacingSpanMm = 200,
                SupportZoneRatio = 0.25,
                FirstStirrupOffsetMm = 50
            });
            Check(warnCase.IsValid && warnCase.Warnings.Count >= 2 && !errCase.IsValid && errCase.Errors.Count >= 1, "ValidateDetailing phân biệt Warnings & Errors");

            Console.WriteLine("PASS: " + _passed + " TCVN 5574:2018 & geometry regression checks; no Revit runtime qualification.");
        }
    }
}
