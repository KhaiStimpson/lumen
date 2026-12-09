namespace Lumen.Roslyn.Symbols;

/// <summary>The packages resolved for one project: compile assemblies, and which packages were found or missing.</summary>
public sealed record PackageResolution(IReadOnlyList<string> Assemblies, IReadOnlyList<string> Found, IReadOnlyList<string> Missing, IReadOnlyList<string> OtherVersion);
