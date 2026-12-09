namespace Lumen.Domain;

/// <summary>A changed file between two commits of a pull request, plus whether history was rewritten in between.</summary>
public sealed record DiffRangeResult(IReadOnlyList<ChangedFile> Files, bool IsForcePush, string? Note);
