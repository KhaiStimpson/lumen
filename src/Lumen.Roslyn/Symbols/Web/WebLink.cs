namespace Lumen.Roslyn.Symbols.Web;

/// <summary>
/// A span of a view, script or stylesheet that goes somewhere, with why in words and the kind a usage search gives it
/// from the other end.
/// </summary>
internal sealed record WebLink(int Line, int Column, int Length, string Name, string Reason, UsageKind Usage, IReadOnlyList<WebTarget> Targets)
{
    /// <summary>A script identifier going to its declaration: shown as a symbol, not a link.</summary>
    public bool IsSymbol { get; init; }

    public CodeSymbolKind Kind { get; init; } = CodeSymbolKind.Unknown;

    /// <summary>False for a declaration's own link (a rule's class going to the markup using it): not a usage of anything.</summary>
    public bool IsUsage { get; init; } = true;
}
