namespace Lumen.Analysis.Tests.Support;

/// <summary>A changed file for triage tests: base text (null = added) and head text (null = deleted).</summary>
internal sealed record TestFile(string Path, string? Base, string? Head);
