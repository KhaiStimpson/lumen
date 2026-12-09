using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>Usage kinds in words, as the results panel writes them.</summary>
public static class UsageLabels
{
    public static string For(SymbolUsage usage) => usage.Kind switch
    {
        UsageKind.Definition => "definition",
        UsageKind.Reference => "reference",
        UsageKind.Implementation => "implementation",
        UsageKind.Override => "override",
        UsageKind.Derived => "derived type",
        UsageKind.Base => "base",
        UsageKind.Call => "call",
        UsageKind.Render => "renders",
        UsageKind.Request when Says(usage, " calls ") => "calls",
        UsageKind.Request when Says(usage, " posts ") => "posts to",
        UsageKind.Request when Says(usage, "link") || Says(usage, "redirect") => "links to",
        UsageKind.Request => "requests",
        UsageKind.ViewModel => "model of",
        UsageKind.TagHelper => "used as tag helper",
        UsageKind.Selector => "selects",
        UsageKind.Load => "loads",
        UsageKind.Markup => "used in markup",
        _ => "reference",
    };

    private static bool Says(SymbolUsage usage, string words) => usage.Enclosing.Contains(words, StringComparison.OrdinalIgnoreCase);

    /// <summary>"reference" / "references", "implementation"…, by what was searched for.</summary>
    public static string Noun(UsageSearch search, int count) => (search, count == 1) switch
    {
        (UsageSearch.Implementations, true) => "implementation",
        (UsageSearch.Implementations, false) => "implementations",
        (UsageSearch.Callers, true) => "call site",
        (UsageSearch.Callers, false) => "call sites",
        (UsageSearch.Bases, true) => "base",
        (UsageSearch.Bases, false) => "bases",
        (_, true) => "reference",
        _ => "references",
    };

    /// <summary>The panel's heading: "References", "Implementations", "Callers", "Bases".</summary>
    public static string Heading(UsageSearch search) => search switch
    {
        UsageSearch.Implementations => "Implementations",
        UsageSearch.Callers => "Callers",
        UsageSearch.Bases => "Bases",
        _ => "References",
    };
}
