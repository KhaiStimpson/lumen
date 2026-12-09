namespace Lumen.Roslyn.Slicing.Report;

public sealed record ReportTimings
{
    public long IndexMs { get; init; }

    public long LinksMs { get; init; }

    public long SlicingMs { get; init; }

    public long TotalMs { get; init; }

    /// <summary>The slices came from the engine's cache, so links and slicing took no time.</summary>
    public bool FromCache { get; init; }

    public int RepositoryFiles { get; init; }

    public int IndexedFiles { get; init; }

    public int ChangedFiles { get; init; }
}
