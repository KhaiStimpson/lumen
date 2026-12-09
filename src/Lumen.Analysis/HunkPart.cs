using Lumen.Domain;

namespace Lumen.Analysis;

/// <summary>Some of a hunk's changed lines, with their own verdict.</summary>
public sealed record HunkPart(ChangeClass Class, FoldKind Fold, IReadOnlyList<string> Reasons, GroupClaim? Group, IReadOnlyList<DiffLine> Lines);
