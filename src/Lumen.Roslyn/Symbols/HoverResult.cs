namespace Lumen.Roslyn.Symbols;

public sealed record HoverResult(
    string Signature,
    CodeSymbolKind Kind,
    string KindLabel,
    DocComment Documentation,
    string ContainingType,
    string Namespace,
    string Assembly,
    bool InMetadata,
    IReadOnlyList<SymbolPlace> Definitions)
{
    /// <summary>For a markup link: why it goes where it does, and the first lines of its target.</summary>
    public LinkHover? Link { get; init; }

    /// <summary><see cref="Signature"/> in classified runs (Roslyn's display parts), concatenating to it; empty when unknown.</summary>
    public IReadOnlyList<SignaturePiece> SignatureParts { get; init; } = [];
}
