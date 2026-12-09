namespace Lumen.Roslyn.Slicing.Report;

/// <summary>Links that touch Shared and Unlinked files: among themselves, and to files inside a feature slice.</summary>
public sealed record ReportLeftoverLinks
{
    public int LeftoverFiles { get; init; }

    public IReadOnlyDictionary<string, int> AmongLeftoversByKind { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, int> ToFeatureByKind { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

    public int FilesLinkedToFeature { get; init; }

    public int FilesLinkedOnlyToLeftovers { get; init; }

    public int OpenLinesInLinkedFiles { get; init; }

    /// <summary>Connected groups of leftover files (links of any kind among them), largest first.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Groups { get; init; } = [];
}
