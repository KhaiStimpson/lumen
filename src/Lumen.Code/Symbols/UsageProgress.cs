namespace Lumen.Roslyn.Symbols;

/// <summary>Progress of a usage search: new results since the last report, and documents searched of the total.</summary>
public sealed record UsageProgress(IReadOnlyList<Usage> Found, int Searched, int Total);
