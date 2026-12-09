using System.Text.RegularExpressions;
using static Lumen.Roslyn.Slicing.LinkResolver;
using static Lumen.Roslyn.Slicing.Links.PageResolution;
using static Lumen.Roslyn.Slicing.Links.ScriptResolution;
using static Lumen.Roslyn.Slicing.Links.ViewResolution;

namespace Lumen.Roslyn.Slicing.Links;

internal static class ScriptEdges
{
    /// <summary>An id declared in more views than this is too common to suggest which one a script means.</summary>
    private const int MaxPossibleIdViews = 3;

    internal static void ScriptLinks(RepositoryIndex index, List<PageRoute> pages, List<Link> links)
    {
        Dictionary<string, List<string>> loadedBy = links.Where(l => l.Kind == EdgeKind.Script && l.To.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
            .GroupBy(l => l.To, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(l => l.From).ToList(), StringComparer.Ordinal);
        // Views declaring each id (distinct, in index order), and each view's ids: a common id is declared in thousands.
        Dictionary<string, List<string>> ids = index.Razor.Values.SelectMany(v => v.Ids.Select(i => (i.Value, v.Path))).GroupBy(x => x.Value, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Path).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        Dictionary<string, HashSet<string>> viewIds = index.Razor.Values.ToDictionary(v => v.Path, v => v.Ids.Select(i => i.Value).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        ILookup<string, string> parents = links.Where(l => l.Kind is EdgeKind.Partial or EdgeKind.ViewComponent or EdgeKind.TagHelper).ToLookup(l => l.To, l => l.From, StringComparer.Ordinal);
        Dictionary<string, List<(PageRoute Page, string Member)>>? handlers = null;

        // Module imports first: a module imported by a page's script is loaded by that page too.
        List<Link> imports = new();
        foreach (ScriptFile script in index.Scripts.Values.Where(s => !s.IsVendored))
        {
            foreach (MarkupRef import in script.Imports)
            {
                if (ResolveImport(index, script.Path, import.Value) is { } target && target != script.Path)
                {
                    imports.Add(new Link(script.Path, target, EdgeKind.Imports, $"`{Path.GetFileName(script.Path)}` imports `{Path.GetFileName(target)}`", import.Line));
                }
            }
        }

        links.AddRange(imports);
        ILookup<string, string> importers = imports.ToLookup(l => l.To, l => l.From, StringComparer.Ordinal);
        GlobalLinks(index, links, imports);

        foreach (ScriptFile script in index.Scripts.Values.Where(s => !s.IsVendored))
        {
            List<string> owners = PagesLoading(index, parents, loadedBy, importers, script.Path);
            foreach (MarkupRef url in script.AjaxUrls)
            {
                foreach (string owner in owners.DefaultIfEmpty(""))
                {
                    ResolveAjax(index, pages, owner, url, links, script.Path);
                }
            }

            foreach (MarkupRef loose in script.LooseAjax)
            {
                links.Add(new Link(script.Path, "", EdgeKind.Possible, $"`{Path.GetFileName(script.Path)}` calls a URL built at run time (`{loose.Value}`, line {loose.Line})", loose.Line));
            }

            foreach (MarkupRef built in script.BuiltUrls)
            {
                handlers ??= HandlersByName(index, pages);
                BuiltUrlLinks(script.Path, built, owners, pages, handlers, links);
            }

            foreach (MarkupRef selector in script.IdSelectors.DistinctBy(s => s.Value))
            {
                List<string> declaring = ids.GetValueOrDefault(selector.Value) ?? [];
                if (declaring.Count == 1)
                {
                    IdLink(index, script.Path, declaring[0], owners, selector, $"declared in `{Path.GetFileName(declaring[0])}`", links);
                }
                else if (declaring.Count > 1 && owners.Where(o => viewIds.TryGetValue(o, out HashSet<string>? declared) && declared.Contains(selector.Value)).Distinct(StringComparer.Ordinal).ToList() is { Count: > 0 and <= MaxPossibleIdViews } loading)
                {
                    // Of the views declaring it, the ones that load this script are the ones it means.
                    foreach (string view in loading)
                    {
                        IdLink(index, script.Path, view, owners, selector, $"declared in `{Path.GetFileName(view)}`, which loads it", links);
                    }
                }
                else if (declaring.Count is > 1 and <= MaxPossibleIdViews)
                {
                    foreach (string view in declaring)
                    {
                        links.Add(new Link(script.Path, view, EdgeKind.Possible, $"`#{selector.Value}` is declared in {declaring.Count} views: `{Path.GetFileName(view)}` is one", selector.Line));
                    }
                }
                else if (declaring.Count > MaxPossibleIdViews)
                {
                    // A common id (`#grid`, `#save`) says nothing about which view a script belongs to. One note, not a
                    // link per view: per view, a large app's scripts × views ran to millions of links.
                    links.Add(new Link(script.Path, "", EdgeKind.Possible, $"`#{selector.Value}` is declared in {declaring.Count:N0} views, too many to tie `{Path.GetFileName(script.Path)}` to one", selector.Line));
                }
            }
        }
    }

    /// <summary>Every page handler by its name ("Summary" → <c>BulkEditModel.OnGetSummaryAsync</c>), case-insensitive.</summary>
    internal static Dictionary<string, List<(PageRoute Page, string Member)>> HandlersByName(RepositoryIndex index, List<PageRoute> pages)
    {
        Dictionary<string, List<(PageRoute, string)>> found = new(StringComparer.OrdinalIgnoreCase);
        foreach (PageRoute page in pages)
        {
            if (page.PageModel is not { } modelPath || !index.CSharp.TryGetValue(modelPath, out CSharpFile? model))
            {
                continue;
            }

            foreach (TypeInfo type in model.Types)
            {
                foreach (MemberInfo member in type.Members.Where(m => IsHandler(m.Name)))
                {
                    string name = HandlerParts(member.Name).Name;
                    if (!found.TryGetValue(name, out List<(PageRoute, string)>? list))
                    {
                        found[name] = list = [];
                    }

                    list.Add((page, $"{modelPath}::{type.SimpleName}.{member.Name}"));
                }
            }
        }

        return found;
    }

    /// <summary>
    /// A URL built at run time ("/Orders/*?handler=Summary") can only suggest: the handlers of that name on pages whose
    /// route fits the pattern (the pages loading the script first, when the page part is unknown), as possible links when
    /// there are one to three, otherwise one note. It never makes membership: a literal prefix is not the whole URL.
    /// </summary>
    private static void BuiltUrlLinks(string script, MarkupRef built, List<string> owners, List<PageRoute> pages, Dictionary<string, List<(PageRoute Page, string Member)>> handlers, List<Link> links)
    {
        string name = Path.GetFileName(script);
        string pattern = built.Value;
        string pagePart = pattern.Split('?')[0];
        Regex? route = pagePart.StartsWith('/') ? new Regex("^" + Regex.Escape(pagePart.TrimEnd('/')).Replace("\\*", "[^?]*", StringComparison.Ordinal) + "(/.*)?$", RegexOptions.IgnoreCase) : null;
        bool Fits(PageRoute page) => route is null || route.IsMatch(page.Route) || route.IsMatch(page.Route + "/x");

        Match handler = Regex.Match(pattern, @"handler=(?<h>\w+)");
        List<(string To, string What)> candidates;
        if (handler.Success)
        {
            List<(PageRoute Page, string Member)> named = (handlers.GetValueOrDefault(handler.Groups["h"].Value) ?? []).Where(h => Fits(h.Page)).ToList();
            if (route is null && named.Where(h => owners.Contains(h.Page.View)).ToList() is { Count: > 0 } loading)
            {
                named = loading;
            }

            candidates = [.. named.Select(h => (h.Member, $"`{h.Member.Split("::")[^1]}`"))];
        }
        else if (route is not null && route.ToString() != "^(/.*)?$")
        {
            candidates = [.. pages.Where(Fits).Select(p => (p.View, $"page `{PageTitle(p.View)}`"))];
        }
        else
        {
            candidates = [];
        }

        if (candidates.Count is > 0 and <= MaxPossibleIdViews)
        {
            foreach ((string to, string what) in candidates)
            {
                links.Add(new Link(script, to, EdgeKind.Possible, $"`{name}` calls `{pattern}`, built at run time: could be {what}", built.Line));
            }
        }
        else
        {
            links.Add(new Link(script, "", EdgeKind.Possible, $"`{name}` calls a URL built at run time (`{pattern}`, line {built.Line})", built.Line));
        }
    }

    /// <summary>
    /// Scripts tied by globals: a script using <c>Shop.OrderLines.render</c> or <c>$(x).bulkSelect(…)</c> needs the one
    /// script that defines <c>Shop.OrderLines</c> or <c>$.fn.bulkSelect</c>. One definer makes membership, unless a
    /// layout loads it (site-wide helpers such as <c>Shop.toast</c> never join a page slice); two or three definers are
    /// possible links; more say nothing. One link per pair of scripts, however many names they share.
    /// </summary>
    private static void GlobalLinks(RepositoryIndex index, List<Link> links, List<Link> imports)
    {
        Dictionary<string, List<string>> definers = new(StringComparer.Ordinal);
        foreach (ScriptFile script in index.Scripts.Values.Where(s => !s.IsVendored))
        {
            foreach (string name in script.Defines.Select(d => d.Value).Distinct(StringComparer.Ordinal))
            {
                if (!definers.TryGetValue(name, out List<string>? list))
                {
                    definers[name] = list = [];
                }

                list.Add(script.Path);
            }
        }

        if (definers.Count == 0)
        {
            return;
        }

        // Site-wide scripts: loaded by a layout, or imported (at any depth) by one that is.
        HashSet<string> siteWide = links.Where(l => l.Kind == EdgeKind.SiteWide && index.Scripts.ContainsKey(l.To)).Select(l => l.To).ToHashSet(StringComparer.Ordinal);
        ILookup<string, string> imported = imports.ToLookup(l => l.From, l => l.To, StringComparer.Ordinal);
        Queue<string> queue = new(siteWide);
        while (queue.Count > 0)
        {
            foreach (string next in imported[queue.Dequeue()].Where(siteWide.Add))
            {
                queue.Enqueue(next);
            }
        }

        foreach (ScriptFile script in index.Scripts.Values.Where(s => !s.IsVendored))
        {
            string name = Path.GetFileName(script.Path);
            HashSet<string> linked = new(StringComparer.Ordinal);
            foreach (MarkupRef use in script.Uses)
            {
                if (DefinedPrefix(definers, use.Value) is not { } defined || definers[defined].Contains(script.Path))
                {
                    continue;
                }

                List<string> found = definers[defined];
                string what = defined.StartsWith("$.fn.", StringComparison.Ordinal) ? $"jQuery plugin `{defined[5..]}`" : $"`{defined}`";
                if (found is [var only] && linked.Add(only))
                {
                    bool siteWideDefiner = siteWide.Contains(only);
                    links.Add(new Link(script.Path, only, siteWideDefiner ? EdgeKind.SiteWide : EdgeKind.UsesGlobal,
                        $"`{name}` uses {what}, defined in {(siteWideDefiner ? "site-wide " : "")}`{Path.GetFileName(only)}`", use.Line));
                }
                else if (found.Count is > 1 and <= MaxPossibleIdViews)
                {
                    foreach (string definer in found.Where(linked.Add))
                    {
                        links.Add(new Link(script.Path, definer, EdgeKind.Possible, $"`{name}` uses {what}, defined in {found.Count} scripts: `{Path.GetFileName(definer)}` is one", use.Line));
                    }
                }
            }
        }
    }

    /// <summary>The longest defined name a use starts with ("Shop.OrderLines.render" → "Shop.OrderLines"), two parts at least.</summary>
    private static string? DefinedPrefix(Dictionary<string, List<string>> definers, string use)
    {
        if (use.StartsWith("$.fn.", StringComparison.Ordinal))
        {
            return definers.ContainsKey(use) ? use : null;
        }

        for (string name = use; name.Contains('.', StringComparison.Ordinal); name = name[..name.LastIndexOf('.')])
        {
            if (definers.ContainsKey(name))
            {
                return name;
            }
        }

        return null;
    }

    /// <summary>
    /// A script's link to the view declaring an id it selects. Growth runs from a page out to its scripts, so a link from a
    /// script to a page only ever adds that page to the slices the script is in: right when it is the one page loading the
    /// script (or none is known), but for a script several pages load (each guarding its own markup with <c>if (el)</c>)
    /// it would pull one page into the others' slices. Then it is a possible link.
    /// </summary>
    private static void IdLink(RepositoryIndex index, string script, string view, List<string> owners, MarkupRef selector, string declared, List<Link> links)
    {
        string name = Path.GetFileName(script);
        bool isPage = index.Razor.TryGetValue(view, out RazorFile? razor) && razor.PageRoute is not null;
        if (isPage && owners.Count > 0 && !(owners.Count == 1 && owners[0] == view))
        {
            string why = owners.Contains(view) ? $"one of the {owners.Count} pages loading it" : "which doesn't load it";
            links.Add(new Link(script, view, EdgeKind.Possible, $"`{name}` selects `#{selector.Value}`, declared in page `{PageTitle(view)}`, {why}", selector.Line));
            return;
        }

        links.Add(new Link(script, view, EdgeKind.IdSelector, $"`{name}` selects `#{selector.Value}`, {declared}", selector.Line));
    }

    /// <summary>
    /// Pages that load a script directly, through a partial, view component or tag helper, or through the scripts that
    /// import it.
    /// </summary>
    private static List<string> PagesLoading(RepositoryIndex index, ILookup<string, string> parents, Dictionary<string, List<string>> loadedBy, ILookup<string, string> importers, string script)
    {
        List<string> pages = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        Queue<string> queue = new();
        queue.Enqueue(script);
        while (queue.Count > 0)
        {
            string node = queue.Dequeue();
            if (!seen.Add(node))
            {
                continue;
            }

            if (index.Scripts.ContainsKey(node))
            {
                foreach (string loader in (loadedBy.GetValueOrDefault(node) ?? []).Concat(importers[node]))
                {
                    queue.Enqueue(loader);
                }

                continue;
            }

            if (index.Razor.TryGetValue(node, out RazorFile? view) && view.PageRoute is not null)
            {
                pages.Add(node);
                continue;
            }

            foreach (string parent in parents[node])
            {
                queue.Enqueue(parent);
            }
        }

        return pages;
    }

    internal static void ResolveAjax(RepositoryIndex index, List<PageRoute> pages, string ownerPage, MarkupRef url, List<Link> links, string from)
    {
        string value = url.Value;
        Match handler = Regex.Match(value, @"handler=(?<h>\w+)");
        string pagePart = value.Split('?')[0];
        if (pagePart.EndsWith("/Index", StringComparison.OrdinalIgnoreCase))
        {
            pagePart = pagePart[..^"/Index".Length];
        }
        PageRoute? page = pagePart.Length > 0 && !pagePart.Contains('{', StringComparison.Ordinal)
            ? PageLookup.For(pages).ByRoute.GetValueOrDefault(pagePart.TrimEnd('/'))
            : PageLookup.For(pages).ByView.GetValueOrDefault(ownerPage);
        if (page?.PageModel is not { } modelPath || !index.CSharp.TryGetValue(modelPath, out CSharpFile? model))
        {
            if (handler.Success)
            {
                links.Add(new Link(from, "", EdgeKind.Possible, $"`{Path.GetFileName(from)}` calls `{value}`, which no page loading it resolves (line {url.Line})", url.Line));
            }

            return;
        }

        if (!handler.Success)
        {
            links.Add(new Link(from, page.View, EdgeKind.Ajax, $"`{Path.GetFileName(from)}` calls page `{PageTitle(page.View)}`", url.Line));
            return;
        }

        List<string> members = HandlerMembers(model, handler.Groups["h"].Value, verb: null).ToList();
        foreach (string member in members)
        {
            links.Add(new Link(from, member, EdgeKind.Ajax, $"`{Path.GetFileName(from)}` calls `?handler={handler.Groups["h"].Value}` → `{member.Split('.')[^1]}`", url.Line));
        }
    }
}
