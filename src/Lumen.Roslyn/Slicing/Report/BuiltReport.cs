namespace Lumen.Roslyn.Slicing.Report;

/// <summary>A built report and the stand-ins it handed out (which the leak check knows are not names).</summary>
public sealed record BuiltReport(SlicingReport Report, IReadOnlySet<string> StandIns);
