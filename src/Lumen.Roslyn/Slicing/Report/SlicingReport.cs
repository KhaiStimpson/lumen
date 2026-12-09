namespace Lumen.Roslyn.Slicing.Report;

/// <summary>
/// The anonymized slicing report: the shape of a repository, a change
/// and the slicer's result, with every name replaced by a per-report pseudonym or left out. Only counts, kinds from
/// this code base, allowlisted framework names and pseudonyms ever go in. Serialized by <see cref="SlicingReportWriter"/>.
/// </summary>
public sealed record SlicingReport
{
    public const string FormatName = "kelpie-slicing-report/1";

    public string Format { get; init; } = FormatName;

    /// <summary>The slicer version, e.g. "slicer/3".</summary>
    public string Slicer { get; init; } = "";

    /// <summary>PullRequest or LocalBranch: the kind of review, never which one.</summary>
    public string Target { get; init; } = "";

    /// <summary>A few plain lines a reader can audit at a glance; built only from the numbers below.</summary>
    public IReadOnlyList<string> Summary { get; init; } = [];

    public ReportOutcome Outcome { get; init; } = new();

    public ReportTimings Timings { get; init; } = new();

    public ReportChange Change { get; init; } = new();

    public ReportRepository Repository { get; init; } = new();

    public ReportConventions Conventions { get; init; } = new();

    public ReportLinks Links { get; init; } = new();

    public ReportDiagnostics Diagnostics { get; init; } = new();

    public IReadOnlyList<ReportSlice> Slices { get; init; } = [];

    /// <summary>Links among changed files, file to file, by kind.</summary>
    public IReadOnlyList<ReportEdge> Edges { get; init; } = [];

    /// <summary>How well symbols resolved in the code workspace.</summary>
    public ReportSymbols Symbols { get; init; } = new();
}
