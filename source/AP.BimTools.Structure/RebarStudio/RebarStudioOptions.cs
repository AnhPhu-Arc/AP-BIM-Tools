namespace AP.BimTools.Structure.RebarStudio;

public enum RebarStudioMode
{
    Auto,
    Beam,
    Column,
    Wall,
    Slab,
    Foundation
}

public sealed class RebarStudioOptions
{
    public RebarStudioMode Mode { get; set; } = RebarStudioMode.Auto;
    public bool ReplaceExisting { get; set; } = true;
    public double CoverMm { get; set; } = 30;

    // Beam - longitudinal layers
    public int BeamTopCount { get; set; } = 3;
    public double BeamTopDiameterMm { get; set; } = 20;
    public int BeamTopLayer2Count { get; set; } = 0;
    public double BeamTopLayer2DiameterMm { get; set; } = 20;
    public int BeamTopLayer3Count { get; set; } = 0;
    public double BeamTopLayer3DiameterMm { get; set; } = 20;

    public int BeamBottomCount { get; set; } = 3;
    public double BeamBottomDiameterMm { get; set; } = 20;
    public int BeamBottomLayer2Count { get; set; } = 0;
    public double BeamBottomLayer2DiameterMm { get; set; } = 20;
    public int BeamBottomLayer3Count { get; set; } = 0;
    public double BeamBottomLayer3DiameterMm { get; set; } = 20;

    public double BeamLayerClearSpacingMm { get; set; } = 25;

    // Beam - support / construction bars
    public int BeamExtraTopCount { get; set; } = 2;
    public double BeamExtraTopDiameterMm { get; set; } = 16;
    public double BeamExtraSupportRatio { get; set; } = 0.25;
    public int BeamExtraBottomCount { get; set; } = 0;
    public double BeamExtraBottomDiameterMm { get; set; } = 16;
    public double BeamExtraBottomMidRatio { get; set; } = 0.35;
    public int BeamHangerCount { get; set; } = 0;
    public double BeamHangerDiameterMm { get; set; } = 12;
    public double BeamHangerDepthRatio { get; set; } = 0.20;
    public int BeamShoulderBarsPerSide { get; set; } = 0;
    public double BeamShoulderDiameterMm { get; set; } = 16;
    public double BeamShoulderDepthRatio { get; set; } = 0.35;
    public int BeamSideBarsPerSide { get; set; } = 0;
    public double BeamSideBarDiameterMm { get; set; } = 12;

    // Beam - stirrup zones
    public double BeamStirrupDiameterMm { get; set; } = 8;
    public double BeamSupportZoneRatio { get; set; } = 0.25;
    public double BeamSupportSpacingMm { get; set; } = 100;
    public double BeamMidSpacingMm { get; set; } = 150;
    public double BeamStirrupStartOffsetMm { get; set; } = 50;

    // Column
    public int ColumnBarsX { get; set; } = 4;
    public int ColumnBarsY { get; set; } = 4;
    public double ColumnMainDiameterMm { get; set; } = 20;
    public double ColumnTieDiameterMm { get; set; } = 8;
    public double ColumnEndZoneRatio { get; set; } = 0.20;
    public double ColumnEndZoneMinMm { get; set; } = 450;
    public double ColumnEndSpacingMm { get; set; } = 100;
    public double ColumnMidSpacingMm { get; set; } = 150;
    public double ColumnStarterDiameterMm { get; set; } = 20;
    public double ColumnStarterEmbedMm { get; set; } = 500;
    public double ColumnStarterProjectionMm { get; set; } = 700;
    public double ColumnLapMultiplier { get; set; } = 40;
    public double ColumnSpliceStaggerMultiplier { get; set; } = 5;
    public double ColumnTopAnchorMm { get; set; } = 300;

    // Wall
    public double WallVerticalDiameterMm { get; set; } = 16;
    public double WallVerticalSpacingMm { get; set; } = 200;
    public double WallHorizontalDiameterMm { get; set; } = 12;
    public double WallHorizontalSpacingMm { get; set; } = 200;
    public bool WallBothFaces { get; set; } = true;
    public int WallBoundaryBars { get; set; } = 2;
    public double WallBoundaryDiameterMm { get; set; } = 20;
    public double WallLapMultiplier { get; set; } = 40;
    public double WallStarterEmbedMm { get; set; } = 500;
    public double WallTopAnchorMm { get; set; } = 300;

    // Slab
    public double SlabBottomXDiameterMm { get; set; } = 12;
    public double SlabBottomXSpacingMm { get; set; } = 200;
    public double SlabBottomYDiameterMm { get; set; } = 12;
    public double SlabBottomYSpacingMm { get; set; } = 200;
    public bool SlabCreateTop { get; set; } = true;
    public double SlabTopXDiameterMm { get; set; } = 10;
    public double SlabTopXSpacingMm { get; set; } = 200;
    public double SlabTopYDiameterMm { get; set; } = 10;
    public double SlabTopYSpacingMm { get; set; } = 200;
    public bool SlabCreateSupportTop { get; set; } = false;
    public double SlabSupportTopDiameterMm { get; set; } = 12;
    public double SlabSupportTopSpacingMm { get; set; } = 150;
    public double SlabSupportBandRatio { get; set; } = 0.25;
    public bool SlabOpeningEdgeRebar { get; set; } = false;

    // Foundation
    public double FoundationBottomXDiameterMm { get; set; } = 16;
    public double FoundationBottomXSpacingMm { get; set; } = 150;
    public double FoundationBottomYDiameterMm { get; set; } = 16;
    public double FoundationBottomYSpacingMm { get; set; } = 150;
    public bool FoundationCreateTop { get; set; } = true;
    public double FoundationTopXDiameterMm { get; set; } = 12;
    public double FoundationTopXSpacingMm { get; set; } = 200;
    public double FoundationTopYDiameterMm { get; set; } = 12;
    public double FoundationTopYSpacingMm { get; set; } = 200;
    public bool FoundationCreateSideBars { get; set; } = false;
    public double FoundationSideDiameterMm { get; set; } = 12;
    public double FoundationSideSpacingMm { get; set; } = 200;
    public bool FoundationCreateConstructionBars { get; set; } = false;
    public double FoundationConstructionDiameterMm { get; set; } = 10;
    public double FoundationConstructionSpacingMm { get; set; } = 300;

    // Documentation / data
    public string MarkPrefix { get; set; } = "AP-RB-";
    public string PresetName { get; set; } = "Default";

    public RebarStudioOptions Clone() => (RebarStudioOptions)MemberwiseClone();
}
