namespace Lumen.Domain;

/// <summary>A commit and the first line of its message.</summary>
public sealed record CommitHeadline(string Sha, string Headline);
