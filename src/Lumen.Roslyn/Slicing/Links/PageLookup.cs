using static Lumen.Roslyn.Slicing.LinkResolver;

namespace Lumen.Roslyn.Slicing.Links;

/// <summary>Pages by route (case-insensitive; the first wins, as a list scan did) and by view.</summary>
internal sealed class PageLookup
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<List<PageRoute>, PageLookup> All = [];

    private PageLookup(List<PageRoute> pages)
    {
        foreach (PageRoute page in pages)
        {
            ByRoute.TryAdd(page.Route, page);
            ByView.TryAdd(page.View, page);
        }
    }

    public Dictionary<string, PageRoute> ByRoute { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, PageRoute> ByView { get; } = new(StringComparer.Ordinal);

    public static PageLookup For(List<PageRoute> pages) => All.GetValue(pages, p => new PageLookup(p));
}
