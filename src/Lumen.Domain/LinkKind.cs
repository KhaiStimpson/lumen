namespace Lumen.Domain;

/// <summary>How one changed file uses another, strongest last.</summary>
public enum LinkKind
{
    References,
    DependsOn,
    Implements,
    Tests,
}
