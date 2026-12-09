using static Lumen.Roslyn.Slicing.LinkResolver;
using static Lumen.Roslyn.Slicing.Links.PageResolution;
using static Lumen.Roslyn.Slicing.Links.ScriptEdges;
using static Lumen.Roslyn.Slicing.Links.ScriptResolution;
using static Lumen.Roslyn.Slicing.Links.ViewResolution;

namespace Lumen.Roslyn.Slicing.Links;

internal static class RazorEdges
{
    internal static void RazorLinks(RepositoryIndex index, Names names, RazorFile view, List<PageRoute> pages, List<Link> links)
    {
        string path = view.Path;
        string name = Path.GetFileName(path);
        string codeBehind = path + ".cs";
        HashSet<string> linked = new(StringComparer.Ordinal) { path, codeBehind };
        if (index.CSharp.TryGetValue(codeBehind, out CSharpFile? model))
        {
            TypeInfo? modelType = model.Types.FirstOrDefault(t => t.DerivesFrom("PageModel") || t.SimpleName.EndsWith("Model", StringComparison.Ordinal));
            string title = view.PageRoute is not null ? $"page `{PageTitle(path)}`" : $"`{name}`";
            links.Add(new Link(path, codeBehind, EdgeKind.PageModel, $"{title} has its PageModel `{modelType?.SimpleName ?? Path.GetFileName(codeBehind)}` in `{Path.GetFileName(codeBehind)}`"));
            links.Add(new Link(codeBehind, path, EdgeKind.PageModel, $"`{modelType?.SimpleName ?? Path.GetFileName(codeBehind)}` renders `{name}`"));

            // The rest of a partial PageModel (Detail.Compose.cshtml.cs) is the same page model.
            if (modelType is not null)
            {
                foreach (string part in index.Named(modelType.SimpleName).Where(t => t.QualifiedName == modelType.QualifiedName && t.Path != codeBehind).Select(t => t.Path).Distinct(StringComparer.Ordinal))
                {
                    links.Add(new Link(path, part, EdgeKind.PageModel, $"{title} has more of its PageModel `{modelType.SimpleName}` in `{Path.GetFileName(part)}`"));
                    links.Add(new Link(part, path, EdgeKind.PageModel, $"`{Path.GetFileName(part)}` is part of `{modelType.SimpleName}`, which renders `{name}`"));
                    linked.Add(part);
                }
            }
        }
        else if (view.Model is { } modelName)
        {
            foreach (TypeInfo modelInfo in names.ResolveRazorModelTypes(modelName, view).Where(t => linked.Add(t.Path)))
            {
                links.Add(new Link(path, modelInfo.Path, EdgeKind.References, $"`{name}` is typed with `@model {modelName.Trim()}`"));
            }
        }

        foreach (MarkupRef injected in view.Injected)
        {
            if (names.ResolveRazorModel(injected.Value, view) is { } service)
            {
                links.Add(new Link(path, service.Path, EdgeKind.Injects, $"`{name}` injects `{service.SimpleName}` (`@inject`)", injected.Line));
                linked.Add(service.Path);
            }
        }

        // Types the view's own C# names (`@Icons.Render(…)`, `new TriageBarModel(…)`), when each resolves to one type it can see.
        foreach (MarkupRef used in view.CodeNames)
        {
            if (names.ResolveRazorModel(used.Value, view) is { } type && linked.Add(type.Path))
            {
                links.Add(new Link(path, type.Path, EdgeKind.References, $"`{name}` uses `{type.SimpleName}`", used.Line));
            }
        }

        foreach (MarkupRef partial in view.Partials)
        {
            if (ResolvePartial(index, path, partial.Value) is { } target)
            {
                links.Add(new Link(path, target, EdgeKind.Partial, $"`{name}` renders partial `{Path.GetFileNameWithoutExtension(target)}`", partial.Line));
            }
        }

        foreach (MarkupRef component in view.ViewComponents)
        {
            foreach (string target in ResolveViewComponent(index, component.Value))
            {
                links.Add(new Link(path, target, EdgeKind.ViewComponent, $"`{name}` invokes view component `{component.Value}`", component.Line));
            }
        }

        foreach (MarkupRef element in view.Elements.DistinctBy(e => e.Value))
        {
            if (ResolveTagHelper(index, element.Value) is { } helper)
            {
                links.Add(new Link(path, helper.Path, EdgeKind.TagHelper, $"`{name}` uses tag helper `<{element.Value}>` (`{helper.SimpleName}`)", element.Line));
            }
        }

        // Tag helpers that target an attribute ([HtmlTargetElement("input", Attributes = "date-picker")]).
        Dictionary<string, List<(string Element, TypeInfo Type)>> attributeHelpers = Lookups.For(index).AttributeTagHelpers();
        if (attributeHelpers.Count > 0)
        {
            foreach (MarkupRef pair in view.ElementAttributes)
            {
                int space = pair.Value.IndexOf(' ', StringComparison.Ordinal);
                (string element, string attribute) = (pair.Value[..space], pair.Value[(space + 1)..]);
                if (!attributeHelpers.TryGetValue(attribute, out List<(string Element, TypeInfo Type)>? helpers))
                {
                    continue;
                }

                foreach (TypeInfo helper in helpers.Where(h => h.Element is "*" || h.Element == element).Select(h => h.Type).Where(t => linked.Add(t.Path)))
                {
                    links.Add(new Link(path, helper.Path, EdgeKind.TagHelper, $"`{name}` uses tag helper `{helper.SimpleName}` (`{attribute}` on `<{element}>`)", pair.Line));
                }
            }
        }

        foreach (MarkupRef script in view.Scripts)
        {
            foreach (string target in ResolveScripts(index, path, script.Value))
            {
                // A layout's scripts are site-wide: they never join a page slice.
                EdgeKind kind = view.IsLayout ? EdgeKind.SiteWide : EdgeKind.Script;
                string how = script.Value.Contains('*', StringComparison.Ordinal) ? $"(`asp-src-include=\"{script.Value}\"`)" : "";
                links.Add(new Link(path, target, kind, $"`{name}` loads `{Path.GetFileName(target)}` {how}".TrimEnd(), script.Line));
            }
        }

        foreach (MarkupRef link in view.PageLinks)
        {
            if (ResolvePage(pages, path, link.Value) is { } target)
            {
                links.Add(new Link(path, target.View, EdgeKind.PageLink, $"`{name}` links to page `{PageTitle(target.View)}`", link.Line));
            }
        }

        foreach (MarkupRef dynamic in view.DynamicPageLinks)
        {
            links.Add(new Link(path, "", EdgeKind.Possible, $"`{name}` links to a page built from `{dynamic.Value.Trim()}` (line {dynamic.Line})", dynamic.Line));
        }

        // Form and Url.Page handlers name the page's own handler methods.
        // Only those posting to this page itself: no asp-page on the element, or one naming this page.
        if (index.CSharp.TryGetValue(codeBehind, out CSharpFile? pageModel))
        {
            foreach (HandlerRef handler in view.HandlerTargets.Where(h => h.Page is null || (!h.PageIsDynamic && ResolvePage(pages, path, h.Page)?.View == path)).DistinctBy(h => h.Handler))
            {
                foreach (string member in HandlerMembers(pageModel, handler.Handler, verb: null))
                {
                    links.Add(new Link(path, member, EdgeKind.Ajax, $"`{name}` posts to handler `{handler.Handler}` → `{member.Split('.')[^1]}`", handler.Line));
                }
            }
        }

        foreach (MarkupRef url in view.AjaxUrls)
        {
            ResolveAjax(index, pages, path, url, links, path);
        }
    }

    /// <summary>
    /// A view's layout and the <c>_ViewStart</c> / <c>_ViewImports</c> files that apply to it, as <see cref="EdgeKind.Layout"/>
    /// links: site-wide, never membership, but they tell the slicer who uses a changed layout. A page or MVC view takes the
    /// layout it sets, else the one its nearest <c>_ViewStart</c> sets (<c>Layout = null</c> opts out); partials, view
    /// component views and templates take no layout and run no <c>_ViewStart</c>, but every view sees its <c>_ViewImports</c>.
    /// </summary>
    internal static void LayoutLinks(RepositoryIndex index, RazorFile view, List<Link> links)
    {
        string path = view.Path;
        string name = Path.GetFileName(path);
        Lookups lookups = Lookups.For(index);
        if (view.IsViewImports)
        {
            if (view.IsViewStart && view.Layout is { } started && ResolveView(index, path, started) is { } startedLayout)
            {
                links.Add(new Link(path, startedLayout, EdgeKind.Layout, $"`{name}` sets layout `{Path.GetFileNameWithoutExtension(startedLayout)}`", view.LayoutLine));
            }

            return;
        }

        foreach (string imports in lookups.AppliesTo(path, "_ViewImports.cshtml"))
        {
            links.Add(new Link(path, imports, EdgeKind.Layout, $"`{name}` takes its usings and tag helpers from `{RelativeTo(path, imports)}`"));
        }

        bool isMainView = view.PageRoute is not null || (IsMvcView(path) && !view.IsPartial && !view.IsLayout);
        if (view.Layout is { } own)
        {
            if (ResolveView(index, path, own) is { } layout && layout != path)
            {
                links.Add(new Link(path, layout, EdgeKind.Layout, $"`{name}` uses layout `{Path.GetFileNameWithoutExtension(layout)}`", view.LayoutLine));
            }
        }

        if (!isMainView)
        {
            return;
        }

        // _ViewStart files run from the root down: the nearest one that sets Layout wins, unless the view sets its own.
        string? inherited = null;
        string setBy = "";
        foreach (string start in lookups.AppliesTo(path, "_ViewStart.cshtml"))
        {
            links.Add(new Link(path, start, EdgeKind.Layout, $"`{name}` runs `{RelativeTo(path, start)}`"));
            if (index.Razor.TryGetValue(start, out RazorFile? startFile) && (startFile.Layout is not null || startFile.NoLayout))
            {
                (inherited, setBy) = (startFile.Layout, start);
            }
        }

        if (view.Layout is null && !view.NoLayout && inherited is not null && ResolveView(index, path, inherited) is { } fromStart && fromStart != path)
        {
            links.Add(new Link(path, fromStart, EdgeKind.Layout, $"`{name}` uses layout `{Path.GetFileNameWithoutExtension(fromStart)}` (set in `{RelativeTo(path, setBy)}`)"));
        }
    }

    /// <summary>How many pages may host one partial before its handler posts stop being tied to each.</summary>
    private const int MaxHandlerHosts = 20;

    /// <summary>
    /// Handlers a partial, view component view or other non-page view posts to. The link runs from the handler to the
    /// view ("`OnPostArchiveAsync` handles the form in `_Actions.cshtml`"), so the view joins that page's slice and the
    /// handler's sub-section, while nothing of the page is pulled into another slice that renders the partial. The
    /// page is the element's <c>asp-page</c> (or <c>Url.Page</c>'s) when literal; with none, each page that renders
    /// the view (through partials and view components) and has that handler. A page chosen at run time is a possible
    /// link to the hosts that have the handler. Layouts post to whatever page they wrap and are skipped.
    /// </summary>
    internal static void HostHandlerLinks(RepositoryIndex index, List<PageRoute> pages, List<Link> links)
    {
        ILookup<string, string> renderedBy = links.Where(l => l.Kind is EdgeKind.Partial or EdgeKind.ViewComponent && index.Razor.ContainsKey(l.To))
            .ToLookup(l => l.To, l => l.From, StringComparer.Ordinal);
        Dictionary<string, List<PageRoute>> hosts = new(StringComparer.Ordinal);
        Dictionary<string, PageRoute> byView = PageLookup.For(pages).ByView;
        List<PageRoute> HostsOf(string view)
        {
            if (hosts.TryGetValue(view, out List<PageRoute>? known))
            {
                return known;
            }

            List<PageRoute> found = new();
            HashSet<string> seen = new(StringComparer.Ordinal) { view };
            Queue<string> queue = new(renderedBy[view]);
            while (queue.Count > 0 && found.Count <= MaxHandlerHosts)
            {
                string next = queue.Dequeue();
                if (!seen.Add(next))
                {
                    continue;
                }

                if (byView.TryGetValue(next, out PageRoute? page))
                {
                    found.Add(page);
                    continue;
                }

                if (index.Razor.TryGetValue(next, out RazorFile? parent) && !parent.IsLayout)
                {
                    foreach (string up in renderedBy[next])
                    {
                        queue.Enqueue(up);
                    }
                }
            }

            return hosts[view] = found;
        }

        foreach (RazorFile view in index.Razor.Values.Where(v => v.PageRoute is null && !v.IsLayout && !v.IsViewImports && v.HandlerTargets.Count > 0))
        {
            string name = Path.GetFileName(view.Path);
            foreach (HandlerRef handler in view.HandlerTargets.DistinctBy(h => (h.Handler, h.Page)))
            {
                List<PageRoute> targets = handler.Page is null || handler.PageIsDynamic
                    ? HostsOf(view.Path)
                    : ResolvePage(pages, view.Path, handler.Page) is { } page ? [page] : [];
                if (targets.Count > MaxHandlerHosts)
                {
                    continue;
                }

                foreach (PageRoute target in targets)
                {
                    if (target.PageModel is not { } modelPath || !index.CSharp.TryGetValue(modelPath, out CSharpFile? model))
                    {
                        continue;
                    }

                    foreach (string member in HandlerMembers(model, handler.Handler, verb: null))
                    {
                        string method = member.Split('.')[^1];
                        links.Add(handler.PageIsDynamic
                            ? new Link(view.Path, member, EdgeKind.Possible, $"`{name}` posts to handler `{handler.Handler}` on a page chosen at run time (`{handler.Page}`); `{PageTitle(target.View)}` renders it and has `{method}`", handler.Line)
                            : new Link(member, view.Path, EdgeKind.Ajax, $"`{method}` handles {(handler.Page is null ? "a form in" : "the post from")} `{name}`{(handler.Page is null ? $", which `{PageTitle(target.View)}` renders" : "")}", handler.Line));
                    }
                }
            }
        }
    }
}
