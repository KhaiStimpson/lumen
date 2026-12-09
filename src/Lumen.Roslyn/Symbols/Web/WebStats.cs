namespace Lumen.Roslyn.Symbols.Web;

/// <summary>Markup link figures for a side: per link kind, and how many views got a C# projection.</summary>
public sealed record WebStats(
    IReadOnlyDictionary<string, LinkResolutionCounts> Links,
    int Views,
    int ViewsProjected,
    int Scripts,
    int ScriptsParsed,
    int Stylesheets,
    TimeSpan BuildTime)
{
    /// <summary>Files that couldn't be read for navigation, each "path: exception": for local diagnosis only, never in a report.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];

    /// <summary>Links that resolved to nothing, each "Kind: name (path:line)": for local diagnosis only, never in a report.</summary>
    public IReadOnlyList<string> UnresolvedLinks { get; init; } = [];
}
