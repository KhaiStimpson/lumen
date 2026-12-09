namespace Lumen.Domain;

/// <summary>Every hunk's triage for one head commit, and the groups that tie hunks together.</summary>
public sealed record TriageResult(IReadOnlyList<HunkTriage> Hunks, IReadOnlyList<TriageGroup> Groups)
{
    public static readonly TriageResult Empty = new([], []);

    /// <summary>Red flags found with the same sources, cached with the triage.</summary>
    public IReadOnlyList<RedFlag> Flags { get; init; } = [];
}
