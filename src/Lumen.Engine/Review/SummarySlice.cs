namespace Lumen.Engine.Review;

/// <summary>One slice as the inbox shows it: its units decide whether it counts as reviewed.</summary>
public sealed record SummarySlice(string Id, string Title, Domain.SliceKind Kind, int OpenLines, int Files, IReadOnlyList<string> Units);
