namespace Lumen.Roslyn.Slicing.Report;

/// <summary>An export: the report's text when it passed the leak check, or where it would have leaked.</summary>
public sealed record SlicingReportExport(string Text, ReportLeak? Leak)
{
    public bool Passed => Leak is null;
}
