namespace Lumen.Roslyn.Slicing.Report;

/// <summary>Identifiers by where they resolved, as counts and percentages (one decimal).</summary>
public sealed record ReportResolution
{
    public int Identifiers { get; init; }

    public double SourcePercent { get; init; }

    public double MetadataPercent { get; init; }

    public double UnresolvedPercent { get; init; }
}
