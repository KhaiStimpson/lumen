using Avalonia;
using Lumen.Contracts;

namespace Lumen.App.Diff;

/// <summary>A pointer or caret on code that has symbols: where, the navigable name there (if any) and its box on screen.</summary>
/// <param name="Anchor">The name's (or token's) box, relative to the editor that raised the event.</param>
public sealed record SymbolPointer(string Path, FilePosition Position, NavigableSpan? Span, Rect Anchor);
