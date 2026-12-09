namespace Lumen.Roslyn.Symbols.Web;

/// <summary>What a mapped piece of a projection was in the view, so a usage found there can say how the view uses it.</summary>
internal enum ProjectionRole
{
    Code,
    Model,
    Inject,
    Using,
    Inherits,
}
