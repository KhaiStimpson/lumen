namespace Lumen.Engine;

/// <summary>
/// One repository's own review settings. The lists add to the global lists rather than replacing them.
/// </summary>
public sealed record RepositoryReviewSettings
{
    public IReadOnlyList<string> MechanicalPaths { get; init; } = [];

    public IReadOnlyList<string> SkippedPaths { get; init; } = [];

    public bool IsEmpty => MechanicalPaths.Count == 0 && SkippedPaths.Count == 0;
}
