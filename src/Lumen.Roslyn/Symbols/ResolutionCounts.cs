namespace Lumen.Roslyn.Symbols;

/// <summary>Identifiers by where they resolve: repository source, framework or package metadata, or nowhere.</summary>
public sealed record ResolutionCounts(int Identifiers, int ToSource, int ToMetadata, int Unresolved)
{
    public static readonly ResolutionCounts Zero = new(0, 0, 0, 0);

    public double SourceShare => Identifiers == 0 ? 0 : (double)ToSource / Identifiers;

    public double MetadataShare => Identifiers == 0 ? 0 : (double)ToMetadata / Identifiers;

    public double UnresolvedShare => Identifiers == 0 ? 0 : (double)Unresolved / Identifiers;

    public double ResolvedShare => Identifiers == 0 ? 0 : (double)(ToSource + ToMetadata) / Identifiers;

    public ResolutionCounts Plus(ResolutionCounts other) => new(Identifiers + other.Identifiers, ToSource + other.ToSource, ToMetadata + other.ToMetadata, Unresolved + other.Unresolved);
}
