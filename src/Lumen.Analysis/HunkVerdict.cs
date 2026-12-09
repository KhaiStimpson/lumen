using Lumen.Domain;

namespace Lumen.Analysis;

/// <summary>A classifier's proof that a hunk is of a given class. <see cref="Reasons"/> are words, never a score.</summary>
public sealed record HunkVerdict(ChangeClass Class, FoldKind Fold, IReadOnlyList<string> Reasons, GroupClaim? Group = null)
{
    /// <summary>
    /// When set, the hunk is reported as these parts instead (for example the moved lines and the lines edited
    /// during the move); each part's span and line count come from its own changed lines.
    /// </summary>
    public IReadOnlyList<HunkPart> Parts { get; init; } = [];
}
