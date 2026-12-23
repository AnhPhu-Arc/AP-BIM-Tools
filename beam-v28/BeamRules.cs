using System;
using System.Collections.Generic;
using System.Linq;

namespace APBeamV28
{
    internal sealed class BarSegmentX
    {
        public double StartX;
        public double EndX;
        public double Length { get { return EndX - StartX; } }
    }

    internal sealed class LongitudinalPlan
    {
        public double[] TopL1Y;
        public double[] TopL2Y;
        public double[] BotL1Y;
        public double[] BotL2Y;
        public double ZTopL1;
        public double ZTopL2;
        public double ZBotL1;
        public double ZBotL2;
        public double TopVerticalClearMm;
        public double BotVerticalClearMm;
        public double MidClearGapMm;
    }

    internal sealed class StirrupZoneGroup
    {
        public string TagSuffix;
        public double[] Stations;
    }

    // All lengths are millimetres. This is detailing, not a structural design solver.
    internal static class BeamRules
    {
        internal static double[] Row(double width, double cover, double tie, double d, int count, bool top)
        {
            if (count < 2 || count > 20 || width <= 0 || cover <= 0 || tie <= 0 || d <= 0)
                throw new ArgumentException("Thông số hàng thép không hợp lệ.");
            double edge = cover + tie + d / 2;
            double pitch = (width - 2 * edge) / (count - 1);
            double min = Math.Max(d, top ? 30 : 25);
            if (pitch - d < min - 0.001)
                throw new ArgumentException("Không đủ khoảng cách thông thủy: " + (pitch - d).ToString("F1") + " mm; yêu cầu sơ bộ " + min + " mm.");
            return Enumerable.Range(0, count).Select(i => edge + i * pitch).ToArray();
        }

        internal static double[] Stations(double length, double offset, double left, double right, double a1, double a2)
        {
            if (length <= 0 || offset <= 0 || offset >= length / 2 || left < offset || right < offset ||
                left + right > length || a1 <= 0 || a2 <= 0)
                throw new ArgumentException("Phân vùng đai không hợp lệ.");
            var result = new List<double>();
            Action<double, double, double> add = (a, b, s) => {
                int n = (int)Math.Ceiling((b - a) / s);
                if (n > 10000) throw new ArgumentException("Quá nhiều đai.");
                if (n == 0) { if (result.Count == 0 || Math.Abs(result.Last() - a) > 0.001) result.Add(a); return; }
                for (int i = 0; i <= n; i++)
                {
                    double x = a + (b - a) * i / n;
                    if (result.Count == 0 || Math.Abs(result.Last() - x) > 0.001) result.Add(x);
                }
            };
            add(offset, left, a1); add(left, length - right, a2); add(length - right, length - offset, a1);
            return result.ToArray();
        }

        internal static double[] RowOrEmpty(double width, double cover, double tie, double d, int count, bool top)
        {
            if (count == 0) return new double[0];
            return Row(width, cover, tie, d, count, top);
        }

        internal static LongitudinalPlan ComputeLongitudinalLayers(
            double width,
            double height,
            double cover,
            double tie,
            double dTopL1,
            int countTopL1,
            double dTopL2,
            int countTopL2,
            double dBotL1,
            int countBotL1,
            double dBotL2,
            int countBotL2,
            bool reserveTopL2Plane,
            bool reserveBotL2Plane,
            double topVerticalClearMm,
            double botVerticalClearMm)
        {
            if (height <= 0 || width <= 0 || cover <= 0 || tie <= 0 || dTopL1 <= 0 || dBotL1 <= 0)
                throw new ArgumentException("Thông số tiết diện hoặc đường kính thép chủ không hợp lệ.");
            if (countTopL2 != 0 && (countTopL2 < 2 || countTopL2 > 20))
                throw new ArgumentException("Số thanh thép trên lớp 2 phải bằng 0 hoặc từ 2 đến 20.");
            if (countBotL2 != 0 && (countBotL2 < 2 || countBotL2 > 20))
                throw new ArgumentException("Số thanh thép dưới lớp 2 phải bằng 0 hoặc từ 2 đến 20.");

            double[] topL1Y = Row(width, cover, tie, dTopL1, countTopL1, true);
            double[] botL1Y = Row(width, cover, tie, dBotL1, countBotL1, false);

            bool hasTopL2 = countTopL2 > 0 || reserveTopL2Plane;
            bool hasBotL2 = countBotL2 > 0 || reserveBotL2Plane;

            double effDTopL2 = hasTopL2 ? (dTopL2 > 0 ? dTopL2 : dTopL1) : dTopL1;
            double effDBotL2 = hasBotL2 ? (dBotL2 > 0 ? dBotL2 : dBotL1) : dBotL1;

            double[] topL2Y = countTopL2 > 0 ? Row(width, cover, tie, effDTopL2, countTopL2, true) : new double[0];
            double[] botL2Y = countBotL2 > 0 ? Row(width, cover, tie, effDBotL2, countBotL2, false) : new double[0];

            double minTvTop = Math.Max(Math.Max(dTopL1, effDTopL2), 30.0);
            double minTvBot = Math.Max(Math.Max(dBotL1, effDBotL2), 25.0);

            double tvTop = topVerticalClearMm > 0 ? topVerticalClearMm : minTvTop;
            double tvBot = botVerticalClearMm > 0 ? botVerticalClearMm : minTvBot;

            if (hasTopL2 && tvTop < minTvTop - 0.001)
                throw new ArgumentException("Khoảng cách thông thủy đứng lớp trên (" + tvTop.ToString("F1") + " mm) nhỏ hơn yêu cầu TCVN " + minTvTop.ToString("F1") + " mm.");
            if (hasBotL2 && tvBot < minTvBot - 0.001)
                throw new ArgumentException("Khoảng cách thông thủy đứng lớp dưới (" + tvBot.ToString("F1") + " mm) nhỏ hơn yêu cầu TCVN " + minTvBot.ToString("F1") + " mm.");

            double zTopL1 = height - cover - tie - dTopL1 / 2.0;
            double zTopL2 = zTopL1 - dTopL1 / 2.0 - tvTop - effDTopL2 / 2.0;

            double zBotL1 = cover + tie + dBotL1 / 2.0;
            double zBotL2 = zBotL1 + dBotL1 / 2.0 + tvBot + effDBotL2 / 2.0;

            double topInnerEdge = hasTopL2 ? (zTopL2 - effDTopL2 / 2.0) : (zTopL1 - dTopL1 / 2.0);
            double botInnerEdge = hasBotL2 ? (zBotL2 + effDBotL2 / 2.0) : (zBotL1 + dBotL1 / 2.0);
            double midGap = topInnerEdge - botInnerEdge;

            double innerTopD = hasTopL2 ? effDTopL2 : dTopL1;
            double innerBotD = hasBotL2 ? effDBotL2 : dBotL1;
            double minMidGap = Math.Max(25.0, Math.Max(innerTopD, innerBotD));

            if (midGap < minMidGap - 0.001)
                throw new ArgumentException("Không đủ chiều cao dầm để bố trí các lớp thép trên & dưới (khe hở còn " + midGap.ToString("F1") + " mm; yêu cầu >= " + minMidGap.ToString("F1") + " mm).");

            return new LongitudinalPlan
            {
                TopL1Y = topL1Y,
                TopL2Y = topL2Y,
                BotL1Y = botL1Y,
                BotL2Y = botL2Y,
                ZTopL1 = zTopL1,
                ZTopL2 = zTopL2,
                ZBotL1 = zBotL1,
                ZBotL2 = zBotL2,
                TopVerticalClearMm = tvTop,
                BotVerticalClearMm = tvBot,
                MidClearGapMm = midGap
            };
        }

        internal static LongitudinalPlan ComputeLongitudinalLayers(
            double width,
            double height,
            double cover,
            double tie,
            double dTopL1,
            int countTopL1,
            double dTopL2,
            int countTopL2,
            double dBotL1,
            int countBotL1,
            double dBotL2,
            int countBotL2,
            bool reserveTopL2Plane,
            bool reserveBotL2Plane)
        {
            return ComputeLongitudinalLayers(
                width, height, cover, tie,
                dTopL1, countTopL1, dTopL2, countTopL2,
                dBotL1, countBotL1, dBotL2, countBotL2,
                reserveTopL2Plane, reserveBotL2Plane,
                0, 0);
        }

        internal static double ComputeSafeHookLegMm(double beamHeightMm, double coverMm, double tieDiameterMm, double barDiameterMm)
        {
            return ComputeSafeHookLegMm(beamHeightMm, coverMm, tieDiameterMm, barDiameterMm, 0);
        }

        internal static double ComputeSafeHookLegMm(double beamHeightMm, double coverMm, double tieDiameterMm, double barDiameterMm, double requestedLegMm)
        {
            if (beamHeightMm <= 0 || coverMm <= 0 || tieDiameterMm <= 0 || barDiameterMm <= 0)
                throw new ArgumentException("Thông số tính đoạn bẻ ke 90° không hợp lệ.");
            double maxSafe = beamHeightMm - 2.0 * (coverMm + tieDiameterMm) - barDiameterMm;
            if (maxSafe <= 0) return 0;
            if (requestedLegMm <= 0) return maxSafe;
            return Math.Min(requestedLegMm, maxSafe);
        }

        internal static BarSegmentX SupportExtraLeftSegment(double beamLengthMm, double coverMm, double tieDiameterMm, double supportExtraRatio)
        {
            if (beamLengthMm <= 0 || coverMm <= 0 || tieDiameterMm <= 0 || supportExtraRatio <= 0 || supportExtraRatio > 0.5)
                throw new ArgumentException("Thông số thép tăng cường gối trái không hợp lệ.");
            double startX = coverMm + tieDiameterMm;
            double endX = beamLengthMm * supportExtraRatio;
            if (endX <= startX + 50.0)
                throw new ArgumentException("Chiều dài thép tăng cường gối trái quá ngắn.");
            return new BarSegmentX { StartX = startX, EndX = endX };
        }

        internal static BarSegmentX SupportExtraRightSegment(double beamLengthMm, double coverMm, double tieDiameterMm, double supportExtraRatio)
        {
            if (beamLengthMm <= 0 || coverMm <= 0 || tieDiameterMm <= 0 || supportExtraRatio <= 0 || supportExtraRatio > 0.5)
                throw new ArgumentException("Thông số thép tăng cường gối phải không hợp lệ.");
            double startX = beamLengthMm * (1.0 - supportExtraRatio);
            double endX = beamLengthMm - (coverMm + tieDiameterMm);
            if (endX <= startX + 50.0)
                throw new ArgumentException("Chiều dài thép tăng cường gối phải quá ngắn.");
            return new BarSegmentX { StartX = startX, EndX = endX };
        }

        internal static BarSegmentX SpanExtraSegment(double beamLengthMm, double spanExtraCutoffRatio)
        {
            if (beamLengthMm <= 0 || spanExtraCutoffRatio < 0 || spanExtraCutoffRatio >= 0.45)
                throw new ArgumentException("Thông số thép tăng cường nhịp không hợp lệ.");
            double startX = beamLengthMm * spanExtraCutoffRatio;
            double endX = beamLengthMm * (1.0 - spanExtraCutoffRatio);
            if (endX <= startX + 50.0)
                throw new ArgumentException("Chiều dài thép tăng cường nhịp quá ngắn.");
            return new BarSegmentX { StartX = startX, EndX = endX };
        }

        internal static double[] ExtraBarYPositions(double width, double cover, double tie, double dExtra, int extraCount, int existingL2Count, bool top)
        {
            if (extraCount == 0) return new double[0];
            if (existingL2Count <= 0)
                return Row(width, cover, tie, dExtra, extraCount, top);

            // When continuous L2 bars already exist on the same layer, distribute all bars uniformly
            // and pick the non-overlapping slots for the extra bars.
            int total = existingL2Count + extraCount;
            double[] allY = Row(width, cover, tie, dExtra, total, top);
            double[] existingY = Row(width, cover, tie, dExtra, existingL2Count, top);
            var available = new List<double>(allY);
            // Remove slots closest to existing continuous L2 bars so extra bars occupy distinct Y positions.
            foreach (double ey in existingY)
            {
                int bestIdx = 0;
                double bestDist = double.MaxValue;
                for (int i = 0; i < available.Count; i++)
                {
                    double dist = Math.Abs(available[i] - ey);
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        bestIdx = i;
                    }
                }
                available.RemoveAt(bestIdx);
            }
            return available.ToArray();
        }

        internal static double[] SideBarZPositions(double zBottomMainCenterMm, double zTopMainCenterMm, double maxSpacingMm)
        {
            if (zTopMainCenterMm <= zBottomMainCenterMm + 50.0 || maxSpacingMm <= 0 || maxSpacingMm > 400.0)
                throw new ArgumentException("Thông số bố trí thép giá không hợp lệ (bước đứng phải <= 400 mm).");
            double spanZ = zTopMainCenterMm - zBottomMainCenterMm;
            int intervals = (int)Math.Ceiling(spanZ / maxSpacingMm);
            if (intervals < 2) intervals = 2;
            var zs = new double[intervals - 1];
            for (int i = 1; i < intervals; i++)
                zs[i - 1] = zBottomMainCenterMm + spanZ * i / intervals;
            return zs;
        }

        internal static StirrupZoneGroup[] GroupStirrupZones(double[] stations, double leftBoundaryMm, double rightStartMm)
        {
            if (stations == null || stations.Length == 0)
                return new StirrupZoneGroup[0];

            var left = new List<double>();
            var mid = new List<double>();
            var right = new List<double>();

            foreach (double x in stations)
            {
                if (x <= leftBoundaryMm + 0.001)
                    left.Add(x);
                else if (x >= rightStartMm - 0.001)
                    right.Add(x);
                else
                    mid.Add(x);
            }

            var groups = new List<StirrupZoneGroup>();
            if (left.Count > 0) groups.Add(new StirrupZoneGroup { TagSuffix = "STIRRUP_L", Stations = left.ToArray() });
            if (mid.Count > 0) groups.Add(new StirrupZoneGroup { TagSuffix = "STIRRUP_M", Stations = mid.ToArray() });
            if (right.Count > 0) groups.Add(new StirrupZoneGroup { TagSuffix = "STIRRUP_R", Stations = right.ToArray() });
            return groups.ToArray();
        }
    }
}
