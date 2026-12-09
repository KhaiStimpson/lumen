namespace Lumen.Roslyn.Slicing.Report;

public sealed record ReportChange
{
    public int Files { get; init; }

    public int ChangedLines { get; init; }

    public int OpenLines { get; init; }

    public int FoldedLines { get; init; }

    public int TestFiles { get; init; }

    public IReadOnlyDictionary<string, int> ByChangeKind { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, ReportCount> ByExtension { get; init; } = new SortedDictionary<string, ReportCount>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, ReportCount> ByRole { get; init; } = new SortedDictionary<string, ReportCount>(StringComparer.Ordinal);

    /// <summary>Changed files the indexer does not read for links, by extension.</summary>
    public IReadOnlyDictionary<string, int> NotIndexedByExtension { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

    /// <summary>Changed files by folder depth (segments above the file).</summary>
    public IReadOnlyDictionary<string, int> ByFolderDepth { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);
}
