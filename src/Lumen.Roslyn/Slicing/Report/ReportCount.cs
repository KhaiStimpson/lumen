namespace Lumen.Roslyn.Slicing.Report;

/// <summary>Files, changed lines and lines left to read (open) for one group.</summary>
public sealed record ReportCount
{
    public int Files { get; init; }

    public int ChangedLines { get; init; }

    public int OpenLines { get; init; }
}
