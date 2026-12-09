namespace Lumen.Roslyn.Symbols;

/// <summary>
/// A place in the code: a head path, 1-based line, 0-based UTF-16 column, the length
/// of the name there, that line's text, the symbol it is about, and where it stands in the review.
/// </summary>
public sealed record SymbolPlace(
    string Path,
    int Line,
    int Column,
    int Length,
    string LineText,
    string Name,
    CodeSymbolKind Kind,
    string Container,
    bool InChange,
    bool OnChangedLine);
