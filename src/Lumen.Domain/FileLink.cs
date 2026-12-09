namespace Lumen.Domain;

/// <summary>A link between two changed files found in the code itself: <c>From</c> uses <c>To</c>.</summary>
public sealed record FileLink(string From, string To, LinkKind Kind);
