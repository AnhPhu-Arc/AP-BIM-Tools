using System;
using System.Collections.Generic;

namespace APBeamV28
{
    internal enum ConcreteGrade
    {
        B20,
        B25,
        B30,
        B35,
        B40
    }

    internal enum SteelGrade
    {
        CB240T,
        CB300T,
        CB300V,
        CB400V,
        CB500V
    }

    internal sealed class TcvnValidationResult
    {
        public List<string> Warnings { get; private set; }
        public List<string> Errors { get; private set; }
        public bool IsValid { get { return Errors.Count == 0; } }

        public TcvnValidationResult()
        {
            Warnings = new List<string>();
            Errors = new List<string>();
        }
    }

    internal sealed class DetailingCheckInput
    {
        public double BeamWidthMm { get; set; }
        public double BeamHeightMm { get; set; }
        public double BeamLengthMm { get; set; }
        public ConcreteGrade Concrete { get; set; }
        public SteelGrade MainSteel { get; set; }
        public SteelGrade StirrupSteel { get; set; }
        public double CoverMm { get; set; }
        public double TieDiameterMm { get; set; }
        public double TopL1DiameterMm { get; set; }
        public int TopL1Count { get; set; }
        public double TopL2DiameterMm { get; set; }
        public int TopL2Count { get; set; }
        public double BotL1DiameterMm { get; set; }
        public int BotL1Count { get; set; }
        public double BotL2DiameterMm { get; set; }
        public int BotL2Count { get; set; }
        public double StirrupSpacingSupportMm { get; set; }
        public double StirrupSpacingSpanMm { get; set; }
        public double SupportZoneRatio { get; set; }
        public double FirstStirrupOffsetMm { get; set; }
        public bool UseEndHooks90 { get; set; }
        public bool EnableSideBars { get; set; }
        public double SideBarDiameterMm { get; set; }
        public bool EnableTopExtraLeft { get; set; }
        public bool EnableTopExtraRight { get; set; }
        public int TopExtraLeftCount { get; set; }
        public int TopExtraRightCount { get; set; }
        public double TopExtraDiameterMm { get; set; }
        public double SupportExtraRatio { get; set; }
        public bool EnableBotExtraSpan { get; set; }
        public int BotExtraSpanCount { get; set; }
        public double BotExtraDiameterMm { get; set; }
        public double SpanExtraCutoffRatio { get; set; }
    }

    // Pure C# detailing & preflight engine according to TCVN 5574:2018 (Section 10.3).
    // All lengths are in millimetres (mm); strengths are in MPa.
    internal static class BeamTcvn5574
    {
        internal static double GetConcreteRb(ConcreteGrade grade)
        {
            switch (grade)
            {
                case ConcreteGrade.B20: return 11.5;
                case ConcreteGrade.B25: return 14.5;
                case ConcreteGrade.B30: return 17.0;
                case ConcreteGrade.B35: return 19.5;
                case ConcreteGrade.B40: return 22.0;
                default: throw new ArgumentOutOfRangeException("grade");
            }
        }

        internal static double GetConcreteRbt(ConcreteGrade grade)
        {
            switch (grade)
            {
                case ConcreteGrade.B20: return 0.90;
                case ConcreteGrade.B25: return 1.05;
                case ConcreteGrade.B30: return 1.15;
                case ConcreteGrade.B35: return 1.30;
                case ConcreteGrade.B40: return 1.40;
                default: throw new ArgumentOutOfRangeException("grade");
            }
        }

        internal static double GetSteelRs(SteelGrade grade)
        {
            switch (grade)
            {
                case SteelGrade.CB240T: return 210.0;
                case SteelGrade.CB300T: return 260.0;
                case SteelGrade.CB300V: return 260.0;
                case SteelGrade.CB400V: return 350.0;
                case SteelGrade.CB500V: return 435.0;
                default: throw new ArgumentOutOfRangeException("grade");
            }
        }

        internal static bool IsRibbedSteel(SteelGrade grade)
        {
            switch (grade)
            {
                case SteelGrade.CB240T:
                case SteelGrade.CB300T:
                    return false;
                case SteelGrade.CB300V:
                case SteelGrade.CB400V:
                case SteelGrade.CB500V:
                    return true;
                default:
                    throw new ArgumentOutOfRangeException("grade");
            }
        }

        internal static double GetSteelEta1(SteelGrade grade)
        {
            return IsRibbedSteel(grade) ? 2.5 : 1.5;
        }

        internal static double GetSteelEta2(double d)
        {
            if (d <= 0) throw new ArgumentException("Đường kính cốt thép phải > 0.");
            return d <= 32.0 ? 1.0 : 0.9;
        }

        internal static string GetSteelDisplayName(SteelGrade grade)
        {
            switch (grade)
            {
                case SteelGrade.CB240T: return "CB240-T";
                case SteelGrade.CB300T: return "CB300-T";
                case SteelGrade.CB300V: return "CB300-V";
                case SteelGrade.CB400V: return "CB400-V";
                case SteelGrade.CB500V: return "CB500-V";
                default: return grade.ToString();
            }
        }

        internal static double BaseAnchorageLength(double d, ConcreteGrade concrete, SteelGrade steel)
        {
            if (d <= 0) throw new ArgumentException("Đường kính cốt thép phải > 0.");
            double rs = GetSteelRs(steel);
            double eta1 = GetSteelEta1(steel);
            double eta2 = GetSteelEta2(d);
            double rbt = GetConcreteRbt(concrete);
            return (rs * d) / (4.0 * eta1 * eta2 * rbt);
        }

        internal static double AnchorageLength(double d, ConcreteGrade concrete, SteelGrade steel, bool inTension)
        {
            return AnchorageLength(d, concrete, steel, inTension, 1.0);
        }

        internal static double AnchorageLength(double d, ConcreteGrade concrete, SteelGrade steel, bool inTension, double asRatio)
        {
            if (asRatio <= 0) throw new ArgumentException("Tỷ lệ diện tích cốt thép phải > 0.");
            double l0 = BaseAnchorageLength(d, concrete, steel);
            double alpha = inTension ? 1.0 : 0.75;
            double calc = alpha * l0 * asRatio;
            double lowerBound = Math.Max(0.3 * l0, Math.Max(15.0 * d, 200.0));
            return Math.Max(calc, lowerBound);
        }

        internal static double LapLength(double d, ConcreteGrade concrete, SteelGrade steel, bool inTension)
        {
            return LapLength(d, concrete, steel, inTension, 1.0);
        }

        internal static double LapLength(double d, ConcreteGrade concrete, SteelGrade steel, bool inTension, double asRatio)
        {
            if (asRatio <= 0) throw new ArgumentException("Tỷ lệ diện tích cốt thép phải > 0.");
            double l0 = BaseAnchorageLength(d, concrete, steel);
            double alpha = inTension ? 1.2 : 0.9;
            double calc = alpha * l0 * asRatio;
            double lowerBound = Math.Max(0.4 * alpha * l0, Math.Max(20.0 * d, 250.0));
            return Math.Max(calc, lowerBound);
        }

        internal static double MinBendDiameter(double d, SteelGrade steel)
        {
            if (d <= 0) throw new ArgumentException("Đường kính cốt thép phải > 0.");
            if (IsRibbedSteel(steel))
                return d < 20.0 ? 5.0 * d : 8.0 * d;
            return d < 20.0 ? 2.5 * d : 4.0 * d;
        }

        internal static double MaxStirrupSpacingSupport(double beamHeightMm)
        {
            if (beamHeightMm <= 0) throw new ArgumentException("Chiều cao dầm phải > 0.");
            if (beamHeightMm <= 450.0)
                return Math.Min(beamHeightMm / 2.0, 150.0);
            return Math.Min(beamHeightMm / 3.0, 300.0);
        }

        internal static double MaxStirrupSpacingSpan(double beamHeightMm)
        {
            if (beamHeightMm <= 0) throw new ArgumentException("Chiều cao dầm phải > 0.");
            return Math.Min(0.75 * beamHeightMm, 500.0);
        }

        internal static bool RequiresSideBars(double beamHeightMm)
        {
            return beamHeightMm >= 700.0;
        }

        internal static TcvnValidationResult ValidateDetailing(DetailingCheckInput input)
        {
            var res = new TcvnValidationResult();
            if (input == null)
            {
                res.Errors.Add("Thiếu dữ liệu kiểm tra cấu tạo.");
                return res;
            }

            if (input.BeamWidthMm <= 0 || input.BeamHeightMm <= 0 || input.BeamLengthMm <= 0)
            {
                res.Errors.Add("Kích thước hình học dầm không hợp lệ.");
                return res;
            }

            // Cover checks (TCVN 5574:2018 Table 19)
            if (input.CoverMm <= 0)
                res.Errors.Add("Lớp bê tông bảo vệ phải > 0 mm.");
            else if (input.CoverMm < 15.0)
                res.Errors.Add("Lớp bê tông bảo vệ quá nhỏ (< 15 mm); TCVN 5574:2018 Bảng 19 yêu cầu >= 20 mm.");
            else if (input.CoverMm < 20.0)
                res.Warnings.Add("Lớp bê tông bảo vệ c=" + input.CoverMm.ToString("F0") + " mm < 20 mm (TCVN 5574:2018 Bảng 19 yêu cầu >= 20 mm trong nhà, khuyến nghị 25 mm).");

            double maxMainD = Math.Max(input.TopL1DiameterMm, input.BotL1DiameterMm);
            if (input.TopL2Count > 0) maxMainD = Math.Max(maxMainD, input.TopL2DiameterMm);
            if (input.BotL2Count > 0) maxMainD = Math.Max(maxMainD, input.BotL2DiameterMm);
            if (input.CoverMm > 0 && input.TieDiameterMm > 0 && (input.CoverMm + input.TieDiameterMm) < maxMainD)
                res.Warnings.Add("Lớp bảo vệ tới thép chủ (" + (input.CoverMm + input.TieDiameterMm).ToString("F1") + " mm) nhỏ hơn d_chủ=" + maxMainD.ToString("F1") + " mm.");

            // Stirrup diameter & spacing checks (TCVN 5574:2018 Section 10.3.4)
            if (input.TieDiameterMm < 6.0)
                res.Errors.Add("Đường kính thép đai phải >= 6 mm theo TCVN 5574:2018.");
            else if (input.BeamHeightMm > 800.0 && input.TieDiameterMm < 8.0)
                res.Warnings.Add("Dầm cao h=" + input.BeamHeightMm.ToString("F0") + " mm (> 800 mm): TCVN 5574:2018 yêu cầu đường kính thép đai >= 8 mm.");

            if (input.StirrupSpacingSupportMm <= 0 || input.StirrupSpacingSpanMm <= 0)
            {
                res.Errors.Add("Bước đai vùng gối và vùng nhịp phải > 0 mm.");
            }
            else
            {
                double sMaxSupport = MaxStirrupSpacingSupport(input.BeamHeightMm);
                double sMaxSpan = MaxStirrupSpacingSpan(input.BeamHeightMm);
                if (input.StirrupSpacingSupportMm > sMaxSupport + 0.001)
                    res.Warnings.Add("Bước đai gối a1=" + input.StirrupSpacingSupportMm.ToString("F0") + " mm vượt ngưỡng s_gối,max=" + sMaxSupport.ToString("F0") + " mm (TCVN 5574:2018).");
                if (input.StirrupSpacingSpanMm > sMaxSpan + 0.001)
                    res.Warnings.Add("Bước đai nhịp a2=" + input.StirrupSpacingSpanMm.ToString("F0") + " mm vượt ngưỡng s_nhịp,max=" + sMaxSpan.ToString("F0") + " mm (TCVN 5574:2018).");
            }

            if (input.SupportZoneRatio <= 0 || input.SupportZoneRatio > 0.5)
                res.Errors.Add("Tỷ lệ vùng gối phải nằm trong khoảng (0, 0.5].");

            if (input.FirstStirrupOffsetMm < input.CoverMm + input.TieDiameterMm / 2.0)
                res.Errors.Add("Đai đầu cách mép gối phải >= c + d_đai/2 (" + (input.CoverMm + input.TieDiameterMm / 2.0).ToString("F1") + " mm).");
            else if (input.FirstStirrupOffsetMm > 50.0 + 0.001)
                res.Warnings.Add("Đai đầu cách mép gối " + input.FirstStirrupOffsetMm.ToString("F0") + " mm (> 50 mm khuyến nghị TCVN 5574:2018).");

            // Side / skin bars checks (TCVN 5574:2018 Section 10.3.2.5)
            if (RequiresSideBars(input.BeamHeightMm) && !input.EnableSideBars)
                res.Warnings.Add("Dầm cao h=" + input.BeamHeightMm.ToString("F0") + " mm (>= 700 mm): TCVN 5574:2018 yêu cầu bố trí thép giá hai bên sườn (bước đứng <= 400 mm, >= D12).");
            if (input.EnableSideBars && input.SideBarDiameterMm < 12.0)
                res.Warnings.Add("Đường kính thép giá " + input.SideBarDiameterMm.ToString("F1") + " mm nhỏ hơn mức khuyến nghị >= 12 mm.");

            // Geometry & multi-layer layout checks via BeamRules
            if (res.Errors.Count == 0)
            {
                try
                {
                    bool hasTopExtra = (input.EnableTopExtraLeft && input.TopExtraLeftCount > 0) ||
                                       (input.EnableTopExtraRight && input.TopExtraRightCount > 0);
                    bool hasBotExtra = input.EnableBotExtraSpan && input.BotExtraSpanCount > 0;

                    double effTopL2D = input.TopL2Count > 0 ? input.TopL2DiameterMm : (hasTopExtra ? input.TopExtraDiameterMm : input.TopL1DiameterMm);
                    double effBotL2D = input.BotL2Count > 0 ? input.BotL2DiameterMm : (hasBotExtra ? input.BotExtraDiameterMm : input.BotL1DiameterMm);

                    var layers = BeamRules.ComputeLongitudinalLayers(
                        input.BeamWidthMm,
                        input.BeamHeightMm,
                        input.CoverMm,
                        input.TieDiameterMm,
                        input.TopL1DiameterMm,
                        input.TopL1Count,
                        effTopL2D,
                        input.TopL2Count,
                        input.BotL1DiameterMm,
                        input.BotL1Count,
                        effBotL2D,
                        input.BotL2Count,
                        hasTopExtra,
                        hasBotExtra);

                    // Validate extra bars horizontal fit & segments
                    if (input.EnableTopExtraLeft)
                    {
                        int totalLeft = input.TopL2Count + input.TopExtraLeftCount;
                        if (input.TopExtraLeftCount < 2 || input.TopExtraLeftCount > 20)
                            res.Errors.Add("Số thanh tăng cường gối trái phải là số nguyên 2–20.");
                        else
                            BeamRules.Row(input.BeamWidthMm, input.CoverMm, input.TieDiameterMm, Math.Max(effTopL2D, input.TopExtraDiameterMm), totalLeft, true);

                        BeamRules.SupportExtraLeftSegment(input.BeamLengthMm, input.CoverMm, input.TieDiameterMm, input.SupportExtraRatio);
                    }

                    if (input.EnableTopExtraRight)
                    {
                        int totalRight = input.TopL2Count + input.TopExtraRightCount;
                        if (input.TopExtraRightCount < 2 || input.TopExtraRightCount > 20)
                            res.Errors.Add("Số thanh tăng cường gối phải phải là số nguyên 2–20.");
                        else
                            BeamRules.Row(input.BeamWidthMm, input.CoverMm, input.TieDiameterMm, Math.Max(effTopL2D, input.TopExtraDiameterMm), totalRight, true);

                        BeamRules.SupportExtraRightSegment(input.BeamLengthMm, input.CoverMm, input.TieDiameterMm, input.SupportExtraRatio);
                    }

                    if (input.EnableBotExtraSpan)
                    {
                        int totalSpan = input.BotL2Count + input.BotExtraSpanCount;
                        if (input.BotExtraSpanCount < 2 || input.BotExtraSpanCount > 20)
                            res.Errors.Add("Số thanh tăng cường nhịp phải là số nguyên 2–20.");
                        else
                            BeamRules.Row(input.BeamWidthMm, input.CoverMm, input.TieDiameterMm, Math.Max(effBotL2D, input.BotExtraDiameterMm), totalSpan, false);

                        BeamRules.SpanExtraSegment(input.BeamLengthMm, input.SpanExtraCutoffRatio);
                    }

                    // Validate stirrup stations
                    double zoneLen = input.BeamLengthMm * input.SupportZoneRatio;
                    BeamRules.Stations(
                        input.BeamLengthMm,
                        input.FirstStirrupOffsetMm,
                        zoneLen,
                        zoneLen,
                        input.StirrupSpacingSupportMm,
                        input.StirrupSpacingSpanMm);

                    // Validate 90-degree hook clearance
                    if (input.UseEndHooks90)
                    {
                        double maxHookTop = BeamRules.ComputeSafeHookLegMm(input.BeamHeightMm, input.CoverMm, input.TieDiameterMm, input.TopL1DiameterMm);
                        double maxHookBot = BeamRules.ComputeSafeHookLegMm(input.BeamHeightMm, input.CoverMm, input.TieDiameterMm, input.BotL1DiameterMm);
                        if (maxHookTop <= 0 || maxHookBot <= 0)
                            res.Errors.Add("Chiều cao dầm không đủ để bẻ ke 90° trong phạm vi lồng đai.");
                        else
                        {
                            double minRecTop = 10.0 * input.TopL1DiameterMm;
                            if (maxHookTop < minRecTop)
                                res.Warnings.Add("Đoạn bẻ ke 90° thép trên bị giới hạn theo chiều cao dầm còn " + maxHookTop.ToString("F0") + " mm (< 10d=" + minRecTop.ToString("F0") + " mm).");
                        }
                    }

                    // Validate side bar Z clearance when enabled
                    if (input.EnableSideBars)
                    {
                        BeamRules.SideBarZPositions(layers.ZBotL1, layers.ZTopL1, 400.0);
                    }
                }
                catch (ArgumentException ex)
                {
                    res.Errors.Add(ex.Message);
                }
            }

            return res;
        }
    }
}
