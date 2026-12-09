namespace Lumen.Roslyn;

/// <summary>Where a trait appears in a type (1-based line in the type's file).</summary>
public sealed record TraitOccurrence(Trait Trait, int Line);
