namespace Lumen.Domain;

/// <summary>
/// The triage verdict for one hunk. <see cref="Reasons"/> are words, never a score.
/// Lines are 1-based and inclusive; <see cref="NewStart"/>/<see cref="NewEnd"/> are null for a pure deletion
/// and <see cref="OldStart"/>/<see cref="OldEnd"/> are null for pure additions.
/// </summary>
public sealed record HunkTriage
{
    public required string Path { get; init; }

    public int? OldStart { get; init; }

    public int? OldEnd { get; init; }

    public int? NewStart { get; init; }

    public int? NewEnd { get; init; }

    public required ChangeClass Class { get; init; }

    /// <summary>Whether the hunk is folded, and as what. Proven-but-worth-seeing hunks (ripple call sites) are Open.</summary>
    public required FoldKind Fold { get; init; }

    public required IReadOnlyList<string> Reasons { get; init; }

    /// <summary>Added plus removed lines in the hunk (context excluded); the unit for "lines per tier".</summary>
    public int ChangedLines { get; init; }

    /// <summary>Set when this hunk belongs to a <see cref="TriageGroup"/> (a rename, a move, a ripple).</summary>
    public string? GroupId { get; init; }
}
