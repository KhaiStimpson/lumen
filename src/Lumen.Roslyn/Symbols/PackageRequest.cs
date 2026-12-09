namespace Lumen.Roslyn.Symbols;

/// <summary>A package a project asks for, with the version text as written (possibly a range or a float).</summary>
public sealed record PackageRequest(string Id, string Version);
