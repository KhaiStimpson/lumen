namespace Lumen.Roslyn.Slicing.Report;

public sealed record ReportDiagnostics
{
    /// <summary>Open lines by where they landed (each file counted once per group).</summary>
    public IReadOnlyDictionary<string, ReportCount> ByGroup { get; init; } = new SortedDictionary<string, ReportCount>(StringComparer.Ordinal);

    /// <summary>Open lines in Shared and Unlinked as a share of all open lines (0 to 1).</summary>
    public double OutsideFeatureShare { get; init; }

    public IReadOnlyDictionary<string, ReportCount> LeftoverByExtension { get; init; } = new SortedDictionary<string, ReportCount>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, ReportCount> LeftoverByRole { get; init; } = new SortedDictionary<string, ReportCount>(StringComparer.Ordinal);

    public int FeatureSlices { get; init; }

    public int OneFileSlices { get; init; }

    public int OversizeThreshold { get; init; }

    public int OversizeSlices { get; init; }

    public int LargestSliceFiles { get; init; }

    public int TestSeededSlices { get; init; }

    public int RepeatedFiles { get; init; }

    public int ExtraPlacements { get; init; }

    public int RepeatedOpenLines { get; init; }

    public ReportLeftoverLinks LeftoverLinks { get; init; } = new();

    /// <summary>Files in "nothing uses it" that a changed file links to, and those links by kind.</summary>
    public int UnusedButLinkedFromChanged { get; init; }

    public IReadOnlyDictionary<string, int> UnusedButLinkedByKind { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

    /// <summary>Files in each handler section kind ("Page", "OnGet", "OnPost"…).</summary>
    public IReadOnlyDictionary<string, int> SectionFiles { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);
}
