namespace Lumen.Roslyn.Slicing.Report;

/// <summary>
/// Markup navigation figures: how many views got a C# projection, scripts parsed, and per link kind how many links
/// resolved to one target (or one answer), several (ambiguous: none shown, or several definitions) or none. Kinds are
/// fixed words; nothing names a file.
/// </summary>
public sealed record ReportMarkup
{
    /// <summary>Ready or NotLoaded.</summary>
    public string Status { get; init; } = "NotLoaded";

    public long BuildMs { get; init; }

    public long SurveyMs { get; init; }

    public int Views { get; init; }

    public int ViewsProjected { get; init; }

    public int Scripts { get; init; }

    public int ScriptsParsed { get; init; }

    public int Stylesheets { get; init; }

    /// <summary>Files that couldn't be read for navigation (an unexpected shape): a count only.</summary>
    public int Unreadable { get; init; }

    public IReadOnlyList<ReportLinkKind> Links { get; init; } = [];

    /// <summary>Identifiers in views' C# (as the views wrote them) by where they resolved.</summary>
    public ReportResolution RazorIdentifiers { get; init; } = new();
}
