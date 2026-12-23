using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

namespace APBeamV28
{
    internal sealed class BeamGeometry
    {
        internal const double MmPerFoot = 304.8;

        public Element Host;
        public XYZ U;
        public XYZ V;
        public XYZ O;
        public double X0, X1, Y0, Y1, Z0, Z1;

        public double Width { get { return (Y1 - Y0) * MmPerFoot; } }
        public double Height { get { return (Z1 - Z0) * MmPerFoot; } }
        public double Length { get { return (X1 - X0) * MmPerFoot; } }

        public XYZ P(double xMm, double yMm, double zMm)
        {
            return O
                + U * (X0 + xMm / MmPerFoot)
                + V * (Y0 + yMm / MmPerFoot)
                + XYZ.BasisZ * (Z0 + zMm / MmPerFoot);
        }
    }

    internal sealed class BeamRebarSpec
    {
        public BeamGeometry Beam;
        public double CoverMm;
        public double TieDiameterMm;

        public RebarBarType TopL1Type;
        public double TopL1D;
        public double[] TopL1Y;
        public double ZTopL1;

        public RebarBarType TopL2Type;
        public double TopL2D;
        public double[] TopL2Y;
        public double ZTopL2;

        public RebarBarType BotL1Type;
        public double BotL1D;
        public double[] BotL1Y;
        public double ZBotL1;

        public RebarBarType BotL2Type;
        public double BotL2D;
        public double[] BotL2Y;
        public double ZBotL2;

        public bool UseEndHooks90;
        public double HookLegTopL1Mm;
        public double HookLegTopL2Mm;
        public double HookLegBotL1Mm;
        public double HookLegBotL2Mm;

        public bool EnableTopExtraLeft;
        public bool EnableTopExtraRight;
        public RebarBarType TopExtraType;
        public double TopExtraD;
        public double[] TopExtraLeftY;
        public BarSegmentX TopExtraLeftSeg;
        public double[] TopExtraRightY;
        public BarSegmentX TopExtraRightSeg;

        public bool EnableBotExtraSpan;
        public RebarBarType BotExtraType;
        public double BotExtraD;
        public double[] BotExtraSpanY;
        public BarSegmentX BotExtraSpanSeg;

        public bool EnableSideBars;
        public RebarBarType SideBarType;
        public double SideBarD;
        public double[] SideBarZ;

        public RebarBarType StirrupType;
        public double[] StirrupStations;
        public double SupportZoneLeftMm;
        public double SupportZoneRightMm;
    }

    internal sealed class BeamBuildSummary
    {
        public int BeamsProcessed;
        public int DeletedOldRebars;
        public int CreatedRebarSets;
        public List<string> Notes;

        public BeamBuildSummary()
        {
            Notes = new List<string>();
        }
    }

    internal static class BeamRebarBuilder
    {
        internal const string TagPrefix = "AP_BEAM_V28";
        private const double MmPerFoot = BeamGeometry.MmPerFoot;

        internal static BeamBuildSummary BuildAll(Document doc, IList<BeamRebarSpec> specs)
        {
            if (doc == null) throw new ArgumentNullException("doc");
            if (specs == null || specs.Count == 0)
                throw new ArgumentException("Không có dầm nào để tạo cốt thép.");

            var summary = new BeamBuildSummary();
            RebarHookType hook135 = FindStirrupHook135(doc);

            using (var tx = new Transaction(doc, "AP Beam Rebar 2.8 - Create"))
            {
                tx.Start();
                try
                {
                    foreach (var spec in specs)
                    {
                        summary.DeletedOldRebars += DeleteManagedRebars(doc, spec.Beam.Host);
                        summary.CreatedRebarSets += BuildSingleBeam(doc, spec, hook135, summary.Notes);
                        summary.BeamsProcessed++;
                    }
                    tx.Commit();
                }
                catch
                {
                    if (tx.GetStatus() == TransactionStatus.Started)
                        tx.RollBack();
                    throw;
                }
            }

            return summary;
        }

        private static int DeleteManagedRebars(Document doc, Element host)
        {
            RebarHostData hostData = RebarHostData.GetRebarHostData(host);
            if (hostData == null) return 0;

            IList<Rebar> existing = hostData.GetRebarsInHost();
            if (existing == null || existing.Count == 0) return 0;

            var toDelete = new List<ElementId>();
            foreach (Rebar rebar in existing)
            {
                if (rebar == null || !rebar.IsValidObject) continue;
                Parameter comments = rebar.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                string text = comments != null ? (comments.AsString() ?? string.Empty) : string.Empty;
                if (text.StartsWith(TagPrefix, StringComparison.Ordinal))
                    toDelete.Add(rebar.Id);
            }

            if (toDelete.Count == 0) return 0;
            doc.Delete(toDelete);
            return toDelete.Count;
        }

        private static int BuildSingleBeam(Document doc, BeamRebarSpec spec, RebarHookType hook135, List<string> notes)
        {
            int created = 0;
            BeamGeometry b = spec.Beam;

            // 1. Continuous longitudinal main bars (Top L1, Top L2, Bot L1, Bot L2)
            double xStartTopL1 = spec.CoverMm + spec.TopL1D / 2.0;
            double xEndTopL1 = b.Length - (spec.CoverMm + spec.TopL1D / 2.0);
            created += CreateLongitudinalGroup(
                doc, b, spec.TopL1Type, spec.TopL1Y, spec.ZTopL1,
                xStartTopL1, xEndTopL1,
                spec.UseEndHooks90, spec.UseEndHooks90, spec.HookLegTopL1Mm, true,
                TagPrefix + "|TOP_L1");

            if (spec.TopL2Y != null && spec.TopL2Y.Length > 0 && spec.TopL2Type != null)
            {
                double xStartTopL2 = spec.CoverMm + spec.TopL2D / 2.0;
                double xEndTopL2 = b.Length - (spec.CoverMm + spec.TopL2D / 2.0);
                created += CreateLongitudinalGroup(
                    doc, b, spec.TopL2Type, spec.TopL2Y, spec.ZTopL2,
                    xStartTopL2, xEndTopL2,
                    spec.UseEndHooks90, spec.UseEndHooks90, spec.HookLegTopL2Mm, true,
                    TagPrefix + "|TOP_L2");
            }

            double xStartBotL1 = spec.CoverMm + spec.BotL1D / 2.0;
            double xEndBotL1 = b.Length - (spec.CoverMm + spec.BotL1D / 2.0);
            created += CreateLongitudinalGroup(
                doc, b, spec.BotL1Type, spec.BotL1Y, spec.ZBotL1,
                xStartBotL1, xEndBotL1,
                spec.UseEndHooks90, spec.UseEndHooks90, spec.HookLegBotL1Mm, false,
                TagPrefix + "|BOT_L1");

            if (spec.BotL2Y != null && spec.BotL2Y.Length > 0 && spec.BotL2Type != null)
            {
                double xStartBotL2 = spec.CoverMm + spec.BotL2D / 2.0;
                double xEndBotL2 = b.Length - (spec.CoverMm + spec.BotL2D / 2.0);
                created += CreateLongitudinalGroup(
                    doc, b, spec.BotL2Type, spec.BotL2Y, spec.ZBotL2,
                    xStartBotL2, xEndBotL2,
                    spec.UseEndHooks90, spec.UseEndHooks90, spec.HookLegBotL2Mm, false,
                    TagPrefix + "|BOT_L2");
            }

            // 2. Top extra bars at left & right supports (placed on Layer 2)
            double extraTopHookLeg = spec.UseEndHooks90
                ? ClampHookLegForZ(spec.ZTopL2, spec.CoverMm + spec.TieDiameterMm + spec.TopExtraD / 2.0, spec.HookLegTopL2Mm)
                : 0;

            if (spec.EnableTopExtraLeft && spec.TopExtraType != null && spec.TopExtraLeftY != null && spec.TopExtraLeftY.Length > 0 && spec.TopExtraLeftSeg != null)
            {
                created += CreateLongitudinalGroup(
                    doc, b, spec.TopExtraType, spec.TopExtraLeftY, spec.ZTopL2,
                    spec.TopExtraLeftSeg.StartX, spec.TopExtraLeftSeg.EndX,
                    spec.UseEndHooks90, false, extraTopHookLeg, true,
                    TagPrefix + "|TOP_EXTRA_L");
            }

            if (spec.EnableTopExtraRight && spec.TopExtraType != null && spec.TopExtraRightY != null && spec.TopExtraRightY.Length > 0 && spec.TopExtraRightSeg != null)
            {
                created += CreateLongitudinalGroup(
                    doc, b, spec.TopExtraType, spec.TopExtraRightY, spec.ZTopL2,
                    spec.TopExtraRightSeg.StartX, spec.TopExtraRightSeg.EndX,
                    false, spec.UseEndHooks90, extraTopHookLeg, true,
                    TagPrefix + "|TOP_EXTRA_R");
            }

            // 3. Bottom extra bars at mid-span (placed on Layer 2, straight)
            if (spec.EnableBotExtraSpan && spec.BotExtraType != null && spec.BotExtraSpanY != null && spec.BotExtraSpanY.Length > 0 && spec.BotExtraSpanSeg != null)
            {
                created += CreateLongitudinalGroup(
                    doc, b, spec.BotExtraType, spec.BotExtraSpanY, spec.ZBotL2,
                    spec.BotExtraSpanSeg.StartX, spec.BotExtraSpanSeg.EndX,
                    false, false, 0, false,
                    TagPrefix + "|BOT_EXTRA_SPAN");
            }

            // 4. Side / skin bars along both faces (when enabled)
            if (spec.EnableSideBars && spec.SideBarType != null && spec.SideBarZ != null && spec.SideBarZ.Length > 0)
            {
                double yLeft = spec.CoverMm + spec.TieDiameterMm + spec.SideBarD / 2.0;
                double yRight = b.Width - (spec.CoverMm + spec.TieDiameterMm + spec.SideBarD / 2.0);
                double xStartSide = spec.CoverMm + spec.TieDiameterMm;
                double xEndSide = b.Length - (spec.CoverMm + spec.TieDiameterMm);
                double[] sideYs = (yRight - yLeft > 1.0) ? new double[] { yLeft, yRight } : new double[] { yLeft };

                foreach (double zSide in spec.SideBarZ)
                {
                    created += CreateLongitudinalGroup(
                        doc, b, spec.SideBarType, sideYs, zSide,
                        xStartSide, xEndSide,
                        false, false, 0, false,
                        TagPrefix + "|SIDE");
                }
            }

            // 5. Closed stirrups grouped by 3 zones (Left support, Mid-span, Right support)
            created += CreateStirrupGroups(doc, spec, hook135, notes);

            return created;
        }

        private static double ClampHookLegForZ(double barZMm, double oppositeLimitZMm, double requestedLegMm)
        {
            double available = Math.Abs(barZMm - oppositeLimitZMm);
            if (available <= 10.0 || requestedLegMm <= 0) return 0;
            return Math.Min(requestedLegMm, available);
        }

        private static int CreateLongitudinalGroup(
            Document doc,
            BeamGeometry beam,
            RebarBarType barType,
            double[] yPositionsMm,
            double zMm,
            double xStartMm,
            double xEndMm,
            bool hookStart,
            bool hookEnd,
            double hookLegMm,
            bool hookDown,
            string commentTag)
        {
            if (barType == null || yPositionsMm == null || yPositionsMm.Length == 0)
                return 0;
            if (xEndMm <= xStartMm + 10.0)
                return 0;

            bool uniform = IsUniformSpacing(yPositionsMm);
            if (yPositionsMm.Length >= 2 && uniform)
            {
                IList<Curve> curves = BuildLongitudinalCurves(beam, yPositionsMm[0], zMm, xStartMm, xEndMm, hookStart, hookEnd, hookLegMm, hookDown);
                Rebar rebar = CreateRebarFromCurvesCompat(
                    doc,
                    RebarStyle.Standard,
                    barType,
                    null,
                    null,
                    beam.Host,
                    beam.V,
                    curves,
                    false,
                    false,
                    true,
                    true);

                if (rebar != null)
                {
                    double arrayLenFt = (yPositionsMm[yPositionsMm.Length - 1] - yPositionsMm[0]) / MmPerFoot;
                    if (arrayLenFt > 1e-4)
                        rebar.GetShapeDrivenAccessor().SetLayoutAsFixedNumber(yPositionsMm.Length, arrayLenFt, true, true, true);
                    SetComment(rebar, commentTag);
                    return 1;
                }
                return 0;
            }

            int count = 0;
            foreach (double y in yPositionsMm)
            {
                IList<Curve> curves = BuildLongitudinalCurves(beam, y, zMm, xStartMm, xEndMm, hookStart, hookEnd, hookLegMm, hookDown);
                Rebar rebar = CreateRebarFromCurvesCompat(
                    doc,
                    RebarStyle.Standard,
                    barType,
                    null,
                    null,
                    beam.Host,
                    beam.V,
                    curves,
                    false,
                    false,
                    true,
                    true);

                if (rebar != null)
                {
                    SetComment(rebar, commentTag);
                    count++;
                }
            }
            return count;
        }

        private static IList<Curve> BuildLongitudinalCurves(
            BeamGeometry beam,
            double yMm,
            double zMm,
            double xStartMm,
            double xEndMm,
            bool hookStart,
            bool hookEnd,
            double hookLegMm,
            bool hookDown)
        {
            var curves = new List<Curve>();
            double dz = hookDown ? -hookLegMm : hookLegMm;
            XYZ pStart = beam.P(xStartMm, yMm, zMm);
            XYZ pEnd = beam.P(xEndMm, yMm, zMm);

            if (hookStart && hookLegMm > 10.0)
                curves.Add(Line.CreateBound(beam.P(xStartMm, yMm, zMm + dz), pStart));

            curves.Add(Line.CreateBound(pStart, pEnd));

            if (hookEnd && hookLegMm > 10.0)
                curves.Add(Line.CreateBound(pEnd, beam.P(xEndMm, yMm, zMm + dz)));

            return curves;
        }

        private static int CreateStirrupGroups(Document doc, BeamRebarSpec spec, RebarHookType hook135, List<string> notes)
        {
            if (spec.StirrupType == null || spec.StirrupStations == null || spec.StirrupStations.Length == 0)
                return 0;

            BeamGeometry b = spec.Beam;
            double yMin = spec.CoverMm + spec.TieDiameterMm / 2.0;
            double yMax = b.Width - (spec.CoverMm + spec.TieDiameterMm / 2.0);
            double zMin = spec.CoverMm + spec.TieDiameterMm / 2.0;
            double zMax = b.Height - (spec.CoverMm + spec.TieDiameterMm / 2.0);

            if (yMax <= yMin + 10.0 || zMax <= zMin + 10.0)
                throw new ArgumentException("Kích thước lòng cốt đai quá nhỏ.");

            StirrupZoneGroup[] groups = BeamRules.GroupStirrupZones(
                spec.StirrupStations,
                spec.SupportZoneLeftMm,
                b.Length - spec.SupportZoneRightMm);

            int created = 0;
            foreach (var group in groups)
            {
                if (group.Stations == null || group.Stations.Length == 0) continue;
                string tag = TagPrefix + "|STIRRUP|" + group.TagSuffix;

                if (group.Stations.Length >= 2 && IsUniformSpacing(group.Stations))
                {
                    Rebar rebar = CreateSingleStirrup(doc, b, spec.StirrupType, hook135, group.Stations[0], yMin, yMax, zMin, zMax, notes);
                    if (rebar != null)
                    {
                        double arrayLenFt = (group.Stations[group.Stations.Length - 1] - group.Stations[0]) / MmPerFoot;
                        if (arrayLenFt > 1e-4)
                            rebar.GetShapeDrivenAccessor().SetLayoutAsFixedNumber(group.Stations.Length, arrayLenFt, true, true, true);
                        SetComment(rebar, tag);
                        created++;
                    }
                }
                else
                {
                    foreach (double x in group.Stations)
                    {
                        Rebar rebar = CreateSingleStirrup(doc, b, spec.StirrupType, hook135, x, yMin, yMax, zMin, zMax, notes);
                        if (rebar != null)
                        {
                            SetComment(rebar, tag);
                            created++;
                        }
                    }
                }
            }

            return created;
        }

        private static Rebar CreateSingleStirrup(
            Document doc,
            BeamGeometry beam,
            RebarBarType stirrupType,
            RebarHookType hook135,
            double xMm,
            double yMin,
            double yMax,
            double zMin,
            double zMax,
            List<string> notes)
        {
            XYZ c0 = beam.P(xMm, yMin, zMax);
            XYZ c1 = beam.P(xMm, yMax, zMax);
            XYZ c2 = beam.P(xMm, yMax, zMin);
            XYZ c3 = beam.P(xMm, yMin, zMin);

            IList<Curve> loop = new List<Curve>
            {
                Line.CreateBound(c0, c1),
                Line.CreateBound(c1, c2),
                Line.CreateBound(c2, c3),
                Line.CreateBound(c3, c0)
            };

            if (hook135 != null)
            {
                try
                {
                    return CreateRebarFromCurvesCompat(
                        doc,
                        RebarStyle.StirrupTie,
                        stirrupType,
                        hook135,
                        hook135,
                        beam.Host,
                        beam.U,
                        loop,
                        true,
                        true,
                        true,
                        true);
                }
                catch
                {
                    if (notes != null && !notes.Contains("Không gắn được móc đai 135° trên một số dầm; đã tự động dựng đai kín chuẩn."))
                        notes.Add("Không gắn được móc đai 135° trên một số dầm; đã tự động dựng đai kín chuẩn.");
                }
            }

            return CreateRebarFromCurvesCompat(
                doc,
                RebarStyle.StirrupTie,
                stirrupType,
                null,
                null,
                beam.Host,
                beam.U,
                loop,
                true,
                true,
                true,
                true);
        }

        // Cross-version helper compatible with Revit 2023-2025 (RebarHookOrientation overload)
        // and Revit 2026-2027 (BarTerminationsData overload) with zero deprecation warnings.
        private static Rebar CreateRebarFromCurvesCompat(
            Document doc,
            RebarStyle style,
            RebarBarType barType,
            RebarHookType startHook,
            RebarHookType endHook,
            Element host,
            XYZ norm,
            IList<Curve> curves,
            bool startHookRight,
            bool endHookRight,
            bool useExistingShapeIfPossible,
            bool createNewShape)
        {
            Assembly revitAsm = typeof(Rebar).Assembly;
            Type btdType = revitAsm.GetType("Autodesk.Revit.DB.Structure.BarTerminationsData");
            if (btdType != null)
            {
                MethodInfo mNew = typeof(Rebar).GetMethod(
                    "CreateFromCurves",
                    new Type[]
                    {
                        typeof(Document), typeof(RebarStyle), typeof(RebarBarType),
                        typeof(Element), typeof(XYZ), typeof(IList<Curve>),
                        btdType, typeof(bool), typeof(bool)
                    });
                if (mNew != null)
                {
                    object btd = Activator.CreateInstance(btdType, new object[] { doc });
                    try
                    {
                        Type orientType = revitAsm.GetType("Autodesk.Revit.DB.Structure.RebarTerminationOrientation");
                        if (startHook != null)
                        {
                            PropertyInfo pStart = btdType.GetProperty("HookTypeIdAtStart");
                            if (pStart != null) pStart.SetValue(btd, startHook.Id, null);
                        }
                        if (endHook != null)
                        {
                            PropertyInfo pEnd = btdType.GetProperty("HookTypeIdAtEnd");
                            if (pEnd != null) pEnd.SetValue(btd, endHook.Id, null);
                        }
                        if (orientType != null)
                        {
                            object oStart = Enum.Parse(orientType, startHookRight ? "Right" : "Left");
                            object oEnd = Enum.Parse(orientType, endHookRight ? "Right" : "Left");
                            PropertyInfo pOS = btdType.GetProperty("TerminationOrientationAtStart");
                            PropertyInfo pOE = btdType.GetProperty("TerminationOrientationAtEnd");
                            if (pOS != null) pOS.SetValue(btd, oStart, null);
                            if (pOE != null) pOE.SetValue(btd, oEnd, null);
                        }

                        return (Rebar)mNew.Invoke(null, new object[]
                        {
                            doc, style, barType, host, norm, curves, btd, useExistingShapeIfPossible, createNewShape
                        });
                    }
                    catch (TargetInvocationException tie)
                    {
                        if (tie.InnerException != null) throw tie.InnerException;
                        throw;
                    }
                    finally
                    {
                        var disp = btd as IDisposable;
                        if (disp != null) disp.Dispose();
                    }
                }
            }

            Type legacyOrient = revitAsm.GetType("Autodesk.Revit.DB.Structure.RebarHookOrientation");
            if (legacyOrient == null)
                throw new InvalidOperationException("Không tìm thấy API Rebar.CreateFromCurves tương thích trên phiên bản Revit này.");

            MethodInfo mLegacy = typeof(Rebar).GetMethod(
                "CreateFromCurves",
                new Type[]
                {
                    typeof(Document), typeof(RebarStyle), typeof(RebarBarType),
                    typeof(RebarHookType), typeof(RebarHookType),
                    typeof(Element), typeof(XYZ), typeof(IList<Curve>),
                    legacyOrient, legacyOrient, typeof(bool), typeof(bool)
                });
            if (mLegacy == null)
                throw new InvalidOperationException("Không tìm thấy overload Rebar.CreateFromCurves tương thích.");

            try
            {
                object oStart = Enum.Parse(legacyOrient, startHookRight ? "Right" : "Left");
                object oEnd = Enum.Parse(legacyOrient, endHookRight ? "Right" : "Left");
                return (Rebar)mLegacy.Invoke(null, new object[]
                {
                    doc, style, barType, startHook, endHook, host, norm, curves, oStart, oEnd, useExistingShapeIfPossible, createNewShape
                });
            }
            catch (TargetInvocationException tie)
            {
                if (tie.InnerException != null) throw tie.InnerException;
                throw;
            }
        }

        private static RebarHookType FindStirrupHook135(Document doc)
        {
            const double targetRad = 135.0 * Math.PI / 180.0;
            var hooks = new FilteredElementCollector(doc)
                .OfClass(typeof(RebarHookType))
                .Cast<RebarHookType>()
                .Where(h => Math.Abs(h.HookAngle - targetRad) < 0.05)
                .ToList();

            if (hooks.Count == 0) return null;

            RebarHookType preferred = hooks.FirstOrDefault(h =>
                h.Name != null &&
                (h.Name.IndexOf("Stirrup", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 h.Name.IndexOf("Tie", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 h.Name.IndexOf("135", StringComparison.OrdinalIgnoreCase) >= 0));

            return preferred ?? hooks[0];
        }

        private static bool IsUniformSpacing(double[] values)
        {
            if (values == null || values.Length <= 2) return true;
            double step = values[1] - values[0];
            if (step <= 0) return false;
            for (int i = 2; i < values.Length; i++)
            {
                if (Math.Abs((values[i] - values[i - 1]) - step) > 0.5)
                    return false;
            }
            return true;
        }

        private static void SetComment(Rebar rebar, string value)
        {
            Parameter p = rebar.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
            if (p != null && !p.IsReadOnly)
                p.Set(value);
        }
    }
}
