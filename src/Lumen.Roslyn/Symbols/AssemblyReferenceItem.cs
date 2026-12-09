namespace Lumen.Roslyn.Symbols;

/// <summary>An old-style <c>&lt;Reference&gt;</c>: an assembly name and, when given, the repository-relative hint path.</summary>
public sealed record AssemblyReferenceItem(string Name, string? HintPath);
