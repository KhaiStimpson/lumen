namespace Lumen.Roslyn.Symbols;

/// <summary>Markup link figures for a side, and the identifiers in views' C# by where they resolved.</summary>
public sealed record MarkupResolution(Web.WebStats Links, ResolutionCounts RazorIdentifiers, int ViewsBound, TimeSpan SurveyTime);
