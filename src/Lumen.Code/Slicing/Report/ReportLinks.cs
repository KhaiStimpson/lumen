namespace Lumen.Roslyn.Slicing.Report;

public sealed record ReportLinks
{
    public int Total { get; init; }

    public IReadOnlyDictionary<string, int> ByKind { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

    /// <summary>Possible links by the class of their reason (never the reason itself).</summary>
    public IReadOnlyDictionary<string, int> PossibleByReason { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

    /// <summary>File-to-file links between two changed files, by kind.</summary>
    public IReadOnlyDictionary<string, int> AmongChangedByKind { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);
}
