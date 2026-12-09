namespace Lumen.Analysis;

/// <summary>Ties a hunk to others that are one idea across the pull request (a rename, a move, a ripple).</summary>
public sealed record GroupClaim(string Key, string Title);
