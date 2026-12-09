namespace Lumen.Roslyn.Slicing;

/// <summary>One output file and the source paths or globs it is built from.</summary>
public sealed record BuildOutput(string Output, IReadOnlyList<string> Inputs, int Line);
