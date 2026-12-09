namespace Lumen.Roslyn;

/// <summary>
/// A structural fact about a type, such as "takes HttpClient" or "throws ProviderOperationException".
/// Keys are normalised so the same fact compares equal across types.
/// </summary>
public sealed record Trait(TraitKind Kind, string Subject)
{
    public string Key => $"{Kind}:{Subject}";

    public string Category => Kind switch
    {
        TraitKind.Throws or TraitKind.SwallowsExceptions => "error-handling",
        TraitKind.Dependency => "dependency",
        TraitKind.Attribute when Subject.Contains("Concurren", StringComparison.Ordinal) ||
                                 Subject.Contains("Lock", StringComparison.Ordinal) => "concurrency",
        TraitKind.Calls => "usage",
        _ => "structure",
    };

    public override string ToString() => Key;
}
