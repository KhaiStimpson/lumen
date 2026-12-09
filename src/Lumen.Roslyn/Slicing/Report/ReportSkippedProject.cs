namespace Lumen.Roslyn.Slicing.Report;

public sealed record ReportSkippedProject
{
    public string Project { get; init; } = "";

    /// <summary>InvalidXml, Unreadable or Other.</summary>
    public string Reason { get; init; } = "";
}
