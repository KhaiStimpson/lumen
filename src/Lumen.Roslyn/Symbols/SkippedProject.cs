namespace Lumen.Roslyn.Symbols;

/// <summary>A project file left out, and why in words.</summary>
public sealed record SkippedProject(string Path, string Reason);
