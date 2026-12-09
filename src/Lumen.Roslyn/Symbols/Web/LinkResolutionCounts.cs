namespace Lumen.Roslyn.Symbols.Web;

/// <summary>How many links of one kind were found, and how they resolved (for the anonymized report).</summary>
public sealed record LinkResolutionCounts(int Resolved, int Ambiguous, int Unresolved);
