namespace Lumen.Roslyn.Symbols;

/// <summary>How a build went, for progress, the SymbolsReady event and the report.</summary>
public sealed record WorkspaceStats(int Files, int SkippedLargeFiles, int Projects, int PackagesFound, int PackagesMissing, TimeSpan ReadTime, TimeSpan Total);
