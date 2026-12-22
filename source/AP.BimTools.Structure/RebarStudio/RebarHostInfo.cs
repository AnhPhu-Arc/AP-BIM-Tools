namespace AP.BimTools.Structure.RebarStudio;

public sealed record RebarHostInfo(string Id, string Name, string TypeName, string LevelName, double LengthMm, double WidthMm, double HeightMm)
{
    public string Display => $"{Name}  |  {TypeName}  |  {LengthMm:0} x {WidthMm:0} x {HeightMm:0} mm";
}
