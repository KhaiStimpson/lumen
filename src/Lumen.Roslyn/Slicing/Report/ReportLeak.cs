namespace Lumen.Roslyn.Slicing.Report;

/// <summary>Where a report would have leaked, shown to the user only, so the report is never written.</summary>
public sealed record ReportLeak(string Field, string Token, string Problem);
