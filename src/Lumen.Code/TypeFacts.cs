namespace Lumen.Roslyn;

public sealed record TypeFacts
{
    public required string Name { get; init; }

    public required string FullName { get; init; }

    public required string Path { get; init; }

    /// <summary>1-based line of the type's identifier.</summary>
    public required int DeclarationLine { get; init; }

    public required int StartLine { get; init; }

    public required int EndLine { get; init; }

    public required bool IsTest { get; init; }

    public required bool IsAbstract { get; init; }

    /// <summary>The last PascalCase word of the name, e.g. "Client" for "MailgunClient".</summary>
    public string? Suffix { get; init; }

    public required IReadOnlyDictionary<string, TraitOccurrence> Traits { get; init; }

    /// <summary>1-based line of the constructor (or primary constructor), if any.</summary>
    public int? ConstructorLine { get; init; }

    public bool Has(Trait trait) => Traits.ContainsKey(trait.Key);

    public IEnumerable<Trait> AllTraits => Traits.Values.Select(o => o.Trait);

    public override string ToString() => FullName;
}
