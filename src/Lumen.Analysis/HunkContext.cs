using Lumen.Domain;

namespace Lumen.Analysis;

/// <summary>What a classifier sees: the whole pull request, plus the one hunk it is asked about.</summary>
public sealed record HunkContext(PullRequestSnapshot Snapshot, ChangedFile File, DiffHunk Hunk)
{
    /// <summary>The file at the merge-base, when it was loaded; proofs that need it decline without it.</summary>
    public string? BaseText { get; init; }

    /// <summary>The file at head, when it was loaded.</summary>
    public string? HeadText { get; init; }

    public TriageSources Sources { get; init; } = TriageSources.None;

    /// <summary>Per-run cache shared by every classifier call (parsed trees, PR-wide analyses).</summary>
    public TriageWorkspace Workspace { get; init; } = new();
}
