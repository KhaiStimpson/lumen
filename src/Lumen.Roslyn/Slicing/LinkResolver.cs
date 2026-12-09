using System.Text.RegularExpressions;
using Lumen.Domain;

namespace Lumen.Roslyn.Slicing;

/// <summary>
/// Builds the <see cref="LinkGraph"/>: C# edges (injection, interface → single implementation, <c>[FromServices]</c>,
/// DbSet use, references, tests), Razor edges (page model, partials, view components, tag helpers, scripts, page links,
/// form handlers), script edges (AJAX to handlers, <c>#id</c> selectors) and WebForms pairing. Every edge carries its
/// reason in words. Anything ambiguous is a possible link and never makes membership.
/// </summary>
public static partial class LinkResolver
{
    /// <summary>An id declared in more views than this is too common to suggest which one a script means.</summary>
    private const int MaxPossibleIdViews = 3;

    private static readonly HashSet<string> Wrappers = new(StringComparer.Ordinal)
    {
        "IEnumerable", "IList", "ICollection", "IReadOnlyList", "IReadOnlyCollection", "List", "Func", "Lazy", "IOptions", "IOptionsSnapshot", "IOptionsMonitor",
    };

    public static LinkGraph Build(RepositoryIndex index)
    {
        List<Link> links = new List<Link>();
        Names resolver = new Names(index);
        List<PageRoute> pages = PageRoutes(index);
        foreach (CSharpFile file in index.CSharp.Values)
        {
            CSharpLinks(index, resolver, file, pages, links);
        }

        foreach (RazorFile view in index.Razor.Values)
        {
            RazorLinks(index, resolver, view, pages, links);
            LayoutLinks(index, view, links);
        }

        HostHandlerLinks(index, pages, links);

        // WebForms first: a master page's scripts are site-wide, which the script links need to know.
        foreach (WebFormsFile form in index.WebForms.Values)
        {
            WebFormsLinks(index, form, links);
        }

        BuildLinks(index, links);
        CollocatedLinks(index, links);
        ScriptLinks(index, pages, links);
        StyleLinks(index, links);

        return new LinkGraph(index, links);
    }

    // ---------------------------------------------------------------- C#

    private static void CSharpLinks(RepositoryIndex index, Names names, CSharpFile file, List<PageRoute> pages, List<Link> links)
    {
        bool isTest = TestPaths.IsTest(file.Path);

        // An integration test that requests a page tests that page: `client.GetAsync("/Orders/Edit/5")`.
        if (isTest)
        {
            foreach (PageRoute page in file.RequestPaths.Select(r => RequestedPage(pages, r)).OfType<PageRoute>().DistinctBy(r => r.View))
            {
                string title = PageTitle(page.View);
                links.Add(new Link(file.Path, page.View, EdgeKind.Tests, $"`{Path.GetFileNameWithoutExtension(file.Path)}` tests page `{title}` (requests it)"));
            }
        }

        foreach (TypeInfo type in file.Types)
        {
            string from = file.Path;
            HashSet<string> injected = new HashSet<string>(StringComparer.Ordinal);
            foreach (TypeRef parameter in type.Injected.Concat(type.Members.SelectMany(m => m.FromServices)))
            {
                Inject(names, file, type, parameter, links, injected, viaFromServices: type.Members.Any(m => m.FromServices.Contains(parameter)));
            }

            // Interfaces it implements: the implementation reaches its contract.
            foreach (TypeRef baseType in type.BaseTypes)
            {
                if (names.Resolve(baseType, file) is { IsInterface: true } contract && contract.Path != from)
                {
                    links.Add(new Link(from, contract.Path, EdgeKind.Implements, $"`{type.SimpleName}` implements `{contract.SimpleName}`"));
                }
            }

            // DbSet use: `_db.Orders` → Order. The DbContext itself is a dead end for growth (it lists every entity).
            foreach (TypeInfo context in type.Names.Select(n => names.ResolveSimple(n, file, type.Names)).OfType<TypeInfo>().Where(IsDbContext).Distinct())
            {
                if (context.Path != from)
                {
                    links.Add(new Link(from, context.Path, EdgeKind.References, $"`{type.SimpleName}` uses `{context.SimpleName}`"));
                }

                foreach ((string property, string entity) in context.DbSets.Where(kv => type.Accessed.Contains(kv.Key)))
                {
                    if (names.ResolveSimple(entity, index.CSharp[context.Path]) is { } entityType && entityType.Path != from)
                    {
                        links.Add(new Link(from, entityType.Path, EdgeKind.DbSet, $"`{type.SimpleName}` uses `{context.SimpleName}.{property}` → `{entityType.SimpleName}`"));
                    }
                }
            }

            // Everything else it names: entities, DTOs, input models, helpers. Tests "test" what they construct.
            // A DbContext names every entity, so nothing grows out of it (it is reached, never expanded).
            IReadOnlySet<string> constructed = type.Constructed;
            foreach (string name in IsDbContext(type) ? (IEnumerable<string>)[] : type.Names)
            {
                if (injected.Contains(name) || names.ResolveSimple(name, file, type.Names) is not { } target || target.Path == from || IsDbContext(target))
                {
                    continue;
                }

                // A partial class is every file that declares part of it.
                foreach (TypeInfo part in names.Parts(target).Where(p => p.Path != from))
                {
                    if (isTest && !TestPaths.IsTest(part.Path))
                    {
                        string kind = constructed.Contains(name) ? "constructs" : "uses";
                        links.Add(new Link(from, part.Path, EdgeKind.Tests, $"`{type.SimpleName}` tests `{target.SimpleName}` ({kind} it)"));
                    }
                    else
                    {
                        links.Add(new Link(from, part.Path, EdgeKind.References, $"`{type.SimpleName}` uses `{target.SimpleName}`"));
                    }
                }
            }

            // Member nodes: a handler or controller action links to what its body names, and to the services it calls
            // through the type's fields (`_orders.Save()` → `IOrderService` → `OrderService`). For sub-sections and AJAX targets.
            foreach (MemberInfo member in type.Members.Where(m => IsEntryMember(type, m)))
            {
                string node = $"{from}::{type.SimpleName}.{member.Name}";
                string what = IsHandler(member.Name) ? "a handler" : "an action";
                links.Add(new Link(node, from, EdgeKind.References, $"`{member.Name}` is {what} of `{type.SimpleName}`"));
                foreach (string name in member.Names)
                {
                    if (type.MemberTypes.TryGetValue(name, out TypeRef? declared))
                    {
                        foreach (TypeInfo service in Services(names, file, declared))
                        {
                            if (service.Path != from && !IsDbContext(service))
                            {
                                links.Add(new Link(node, service.Path, EdgeKind.References, $"`{member.Name}` calls `{service.SimpleName}` (through `{name}`)"));
                            }
                        }

                        continue;
                    }

                    if (names.ResolveSimple(name, file, member.Names) is { } target && target.Path != from && !IsDbContext(target))
                    {
                        links.Add(new Link(node, target.Path, EdgeKind.References, $"`{member.Name}` uses `{target.SimpleName}`"));
                    }
                }

                // What it reads from the database: `_db.Orders` in the handler → `Order`.
                foreach (TypeInfo context in type.MemberTypes.Where(kv => member.Names.Contains(kv.Key)).Select(kv => names.Resolve(kv.Value, file)).OfType<TypeInfo>().Where(IsDbContext).Distinct())
                {
                    foreach ((string property, string entity) in context.DbSets.Where(kv => member.Accessed.Contains(kv.Key)))
                    {
                        if (names.ResolveSimple(entity, index.CSharp[context.Path]) is { } entityType && entityType.Path != from)
                        {
                            links.Add(new Link(node, entityType.Path, EdgeKind.DbSet, $"`{member.Name}` uses `{context.SimpleName}.{property}` → `{entityType.SimpleName}`"));
                        }
                    }
                }
            }
        }

        // A tag helper (or any C#) that writes a script tag loads that script.
        foreach (string literal in file.PathLiterals)
        {
            foreach (string src in ScriptPaths(literal))
            {
                if (ResolveScript(index, file.Path, src) is { } script)
                {
                    links.Add(new Link(file.Path, script, EdgeKind.Script, $"`{Path.GetFileName(file.Path)}` writes a script tag for `{Path.GetFileName(script)}`"));
                }
            }
        }
    }

    private static void Inject(Names names, CSharpFile file, TypeInfo type, TypeRef parameter, List<Link> links, HashSet<string> injected, bool viaFromServices)
    {
        string verb = viaFromServices ? "takes [FromServices]" : "injects";
        if (Wrappers.Contains(parameter.Name) && parameter.Arguments.Count > 0)
        {
            // IEnumerable<T> and friends: whatever is registered, so a possible link.
            foreach (TypeRef argument in parameter.Arguments)
            {
                injected.Add(argument.Name);
                if (names.Resolve(argument, file) is { } inner)
                {
                    foreach (TypeInfo candidate in Implementations(names, inner).DefaultIfEmpty(inner))
                    {
                        links.Add(new Link(file.Path, candidate.Path, EdgeKind.Possible, $"`{type.SimpleName}` {verb} `{parameter}`: `{candidate.SimpleName}` may be one of them"));
                    }
                }
            }

            return;
        }

        injected.Add(parameter.Name);
        if (names.Resolve(parameter, file) is not { } target || target.Path == file.Path)
        {
            return;
        }

        if (!target.IsInterface)
        {
            foreach (TypeInfo part in names.Parts(target).Where(p => p.Path != file.Path))
            {
                links.Add(new Link(file.Path, part.Path, EdgeKind.Injects, $"`{type.SimpleName}` {verb} `{target.SimpleName}`"));
            }

            return;
        }

        links.Add(new Link(file.Path, target.Path, EdgeKind.Injects, $"`{type.SimpleName}` {verb} `{target.SimpleName}`"));
        List<TypeInfo> implementations = Implementations(names, target);
        if (implementations.Count == 1)
        {
            TypeInfo impl = implementations[0];
            foreach (TypeInfo part in names.Parts(impl).Where(p => p.Path != file.Path))
            {
                links.Add(new Link(file.Path, part.Path, EdgeKind.Injects, $"`{type.SimpleName}` {verb} `{target.SimpleName}` → `{impl.SimpleName}`"));
            }
        }
        else
        {
            foreach (TypeInfo impl in implementations)
            {
                links.Add(new Link(file.Path, impl.Path, EdgeKind.Possible,
                    $"`{type.SimpleName}` {verb} `{target.SimpleName}`, which has {implementations.Count} implementations: `{impl.SimpleName}` is one"));
            }
        }
    }

    private static List<TypeInfo> Implementations(Names names, TypeInfo contract) => names.Implementations(contract);

    /// <summary>What a field of this type stands for: the type itself, and an interface's one implementation.</summary>
    private static IEnumerable<TypeInfo> Services(Names names, CSharpFile file, TypeRef declared)
    {
        if (Wrappers.Contains(declared.Name) || names.Resolve(declared, file) is not { } target)
        {
            yield break;
        }

        yield return target;
        if (target.IsInterface && Implementations(names, target) is [var only])
        {
            yield return only;
        }
    }

    /// <summary>A member a request enters through: a Razor Pages handler, or a controller's public action.</summary>
    public static bool IsEntryMember(TypeInfo type, MemberInfo member) =>
        IsHandler(member.Name) || (type.IsController && member is { Kind: "method", IsPublic: true } && !member.Attributes.Contains("NonAction"));

    /// <summary>
    /// The page a requested path names: "/Orders/Edit/5" and "/Orders/Edit?x=1" are page `/Orders/Edit`. Trailing
    /// segments are dropped only when they are values (digits, or an interpolated hole), never a word.
    /// </summary>
    private static PageRoute? RequestedPage(List<PageRoute> pages, string request)
    {
        string path = request.Split('?', '#')[0];
        Dictionary<string, PageRoute> byRoute = PageLookup.For(pages).ByRoute;
        while (true)
        {
            string clean = path.TrimEnd('/');
            if (clean.EndsWith("/Index", StringComparison.OrdinalIgnoreCase))
            {
                clean = clean[..^"/Index".Length];
            }

            if (byRoute.GetValueOrDefault(clean.Length == 0 ? "/" : clean) is { } page)
            {
                return page;
            }

            int cut = clean.LastIndexOf('/');
            string last = cut < 0 ? "" : clean[(cut + 1)..];
            if (cut <= 0 || !(last.Contains("{}", StringComparison.Ordinal) || last.Any(char.IsDigit)))
            {
                return null;
            }

            path = clean[..cut];
        }
    }

    public static bool IsDbContext(TypeInfo type) => type.DerivesFrom("DbContext") || type.DerivesFrom("IdentityDbContext") || type.DbSets.Count > 0;

    /// <summary>Razor Pages handlers: OnGet, OnPostSave, OnPostSaveAsync…</summary>
    public static bool IsHandler(string member) => HandlerName().IsMatch(member);

    /// <summary>"OnPostSaveAsync" → ("Post", "Save"); "OnGet" → ("Get", "").</summary>
    public static (string Verb, string Name) HandlerParts(string member)
    {
        Match m = HandlerName().Match(member);
        return (m.Groups["verb"].Value, m.Groups["name"].Value);
    }

    [GeneratedRegex(@"^On(?<verb>Get|Post|Put|Delete|Patch)(?<name>[A-Z]\w*?)?(?:Async)?$")]
    private static partial Regex HandlerName();

    // ---------------------------------------------------------------- Razor

    /// <summary>A page and its route: "/Orders/Edit" (route template stripped), with its .cshtml path.</summary>
    public sealed record PageRoute(string Route, string View, string? PageModel);

    private static List<PageRoute> PageRoutes(RepositoryIndex index)
    {
        List<PageRoute> routes = new List<PageRoute>();
        foreach (RazorFile view in index.Razor.Values.Where(v => v.PageRoute is not null))
        {
            string path = view.Path;
            string rooted = "/" + path;
            int pagesAt = rooted.IndexOf("/Pages/", StringComparison.Ordinal);
            if (pagesAt < 0)
            {
                continue;
            }

            string? area = AreaOf(rooted);
            string relative = rooted[(pagesAt + "/Pages/".Length)..^".cshtml".Length];
            if (relative.EndsWith("Index", StringComparison.Ordinal))
            {
                relative = relative[..^"Index".Length].TrimEnd('/');
            }

            string route = "/" + (area is null ? "" : area + "/") + relative;
            string template = view.PageRoute!;
            if (template.StartsWith('/'))
            {
                route = template.Split('{')[0].TrimEnd('/');
            }

            string? model = index.CSharp.ContainsKey(path + ".cs") ? path + ".cs" : null;
            routes.Add(new PageRoute(route.Length == 0 ? "/" : route, path, model));
        }

        return routes;
    }

    private static string? AreaOf(string path)
    {
        Match m = Regex.Match("/" + path.TrimStart('/'), @"/Areas/(?<area>[^/]+)/");
        return m.Success ? m.Groups["area"].Value : null;
    }

    private static void RazorLinks(RepositoryIndex index, Names names, RazorFile view, List<PageRoute> pages, List<Link> links)
    {
        string path = view.Path;
        string name = Path.GetFileName(path);
        string codeBehind = path + ".cs";
        HashSet<string> linked = new HashSet<string>(StringComparer.Ordinal) { path, codeBehind };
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
    private static void LayoutLinks(RepositoryIndex index, RazorFile view, List<Link> links)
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
    private static void HostHandlerLinks(RepositoryIndex index, List<PageRoute> pages, List<Link> links)
    {
        ILookup<string, string> renderedBy = links.Where(l => l.Kind is EdgeKind.Partial or EdgeKind.ViewComponent && index.Razor.ContainsKey(l.To))
            .ToLookup(l => l.To, l => l.From, StringComparer.Ordinal);
        Dictionary<string, List<PageRoute>> hosts = new Dictionary<string, List<PageRoute>>(StringComparer.Ordinal);
        Dictionary<string, PageRoute> byView = PageLookup.For(pages).ByView;
        List<PageRoute> HostsOf(string view)
        {
            if (hosts.TryGetValue(view, out List<PageRoute>? known))
            {
                return known;
            }

            List<PageRoute> found = new List<PageRoute>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal) { view };
            Queue<string> queue = new Queue<string>(renderedBy[view]);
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

    private static bool IsMvcView(string path) =>
        ("/" + path).Contains("/Views/", StringComparison.Ordinal) && !path.Contains("/Components/", StringComparison.Ordinal)
        && !path.Contains("/DisplayTemplates/", StringComparison.Ordinal) && !path.Contains("/EditorTemplates/", StringComparison.Ordinal);

    /// <summary>"Pages/Orders/Edit.cshtml" and "Pages/_ViewStart.cshtml" → "../_ViewStart.cshtml"; same folder → the file name.</summary>
    private static string RelativeTo(string from, string to)
    {
        string fromDir = Path.GetDirectoryName(from)?.Replace('\\', '/') ?? "";
        string toDir = Path.GetDirectoryName(to)?.Replace('\\', '/') ?? "";
        if (fromDir == toDir)
        {
            return Path.GetFileName(to);
        }

        return fromDir.StartsWith(toDir + "/", StringComparison.Ordinal) || toDir.Length == 0
            ? string.Concat(Enumerable.Repeat("../", fromDir.Split('/').Length - (toDir.Length == 0 ? 0 : toDir.Split('/').Length))) + Path.GetFileName(to)
            : to;
    }

    /// <summary>
    /// Finds a view the way Razor's view engine does, without knowing the project root: a path ("~/Pages/Shared/_X.cshtml",
    /// "../Shared/_X") is looked up directly; a bare name ("_Layout", "_OrderLines") is looked for in the view's folder, then
    /// each folder above it, and beside each in <c>Shared</c>, <c>Pages/Shared</c> and <c>Views/Shared</c>; the nearest
    /// wins. Off that path, only a name declared once in the repository (a Razor class library's view) resolves.
    /// </summary>
    private static string? ResolveView(RepositoryIndex index, string from, string name)
    {
        Lookups lookups = Lookups.For(index);
        string file = name.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase) ? name : name + ".cshtml";
        string fromDir = Path.GetDirectoryName(from)?.Replace('\\', '/') ?? "";
        // "~/Pages/Shared/_X.cshtml" and "../Shared/_X.cshtml" are paths; "Orders/_Row" is a name searched like any other.
        if (file.Contains('/', StringComparison.Ordinal) && (file.StartsWith('~') || file.StartsWith('/') || name.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase)))
        {
            if (file.StartsWith('~') || file.StartsWith('/'))
            {
                string suffix = "/" + file.TrimStart('~', '/');
                List<string> matches = lookups.RazorNamed(Path.GetFileName(file)).Where(c => ("/" + c).EndsWith(suffix, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count <= 1)
                {
                    return matches.FirstOrDefault();
                }

                // One per project: the one in the view's own project (the longest shared prefix) when that is unique.
                int best = matches.Max(m => CommonPrefix(m, from));
                List<string> closest = matches.Where(m => CommonPrefix(m, from) == best).ToList();
                return closest.Count == 1 ? closest[0] : null;
            }

            return lookups.RazorAt(Normalize(fromDir.Length == 0 ? file : fromDir + "/" + file));
        }

        for (string dir = fromDir; ; dir = dir.Contains('/', StringComparison.Ordinal) ? dir[..dir.LastIndexOf('/')] : "")
        {
            string prefix = dir.Length == 0 ? "" : dir + "/";
            foreach (string folder in (string[])["", "Shared/", "Pages/Shared/", "Views/Shared/"])
            {
                if (lookups.RazorAt(prefix + folder + file) is { } found)
                {
                    return found;
                }
            }

            if (dir.Length == 0)
            {
                break;
            }
        }

        List<string> anywhere = lookups.RazorNamed(file);
        return anywhere.Count == 1 ? anywhere[0] : null;
    }

    /// <summary>Resolves "." and ".." segments: "Pages/Orders/../Shared/_X.cshtml" → "Pages/Shared/_X.cshtml".</summary>
    private static string Normalize(string path)
    {
        List<string> parts = new List<string>();
        foreach (string part in path.Split('/'))
        {
            if (part is "" or ".")
            {
                continue;
            }

            if (part == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }

                continue;
            }

            parts.Add(part);
        }

        return string.Join('/', parts);
    }

    private static string PageTitle(string viewPath)
    {
        string rooted = "/" + viewPath;
        int at = rooted.IndexOf("/Pages/", StringComparison.Ordinal);
        string title = at < 0 ? Path.GetFileNameWithoutExtension(viewPath) : rooted[(at + "/Pages/".Length)..^".cshtml".Length];
        return AreaOf(rooted) is { } area ? $"{area}/{title}" : title;
    }

    /// <summary>
    /// A partial is found the way Razor finds it (<see cref="ResolveView"/>): the page's folder, the folders above it and
    /// their Shared folders. A same-named partial in a sibling folder is not on that path and is never picked over the
    /// shared one.
    /// </summary>
    private static string? ResolvePartial(RepositoryIndex index, string from, string name) => ResolveView(index, from, name);

    private static List<string> ResolveViewComponent(RepositoryIndex index, string name) =>
        Lookups.For(index).ViewComponents.GetOrAdd(name, n => [.. FindViewComponent(index, n)]);

    private static IEnumerable<string> FindViewComponent(RepositoryIndex index, string name)
    {
        TypeInfo? type = index.Types.FirstOrDefault(t => t.SimpleName == name + "ViewComponent" || t.AttributeText.Any(a => a.Contains($"\"{name}\"", StringComparison.Ordinal) && a.StartsWith("ViewComponent", StringComparison.Ordinal)));
        if (type is not null)
        {
            yield return type.Path;
        }

        foreach (string view in index.Razor.Keys.Where(p => p.Contains($"/Components/{name}/", StringComparison.OrdinalIgnoreCase)))
        {
            yield return view;
        }
    }

    private static TypeInfo? ResolveTagHelper(RepositoryIndex index, string element) =>
        Lookups.For(index).TagHelpers.GetOrAdd(element, e => FindTagHelper(index, e));

    private static TypeInfo? FindTagHelper(RepositoryIndex index, string element)
    {
        List<TypeInfo> byAttribute = index.Types.Where(t => t.AttributeText.Any(a => a.Contains($"\"{element}\"", StringComparison.Ordinal) && a.StartsWith("HtmlTargetElement", StringComparison.Ordinal))).ToList();
        if (byAttribute.Count == 1)
        {
            return byAttribute[0];
        }

        IReadOnlyList<TypeInfo> byName = index.Named(MarkupReaders.Pascal(element) + "TagHelper");
        return byName.Count == 1 ? byName[0] : null;
    }

    private static IEnumerable<string> ScriptPaths(string literal) =>
        literal.Contains("<script", StringComparison.OrdinalIgnoreCase)
            ? Regex.Matches(literal, @"src\s*=\s*['""]?(?<src>[^'"" >]+\.js)").Select(m => m.Groups["src"].Value)
            : literal.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ? [literal] : [];

    private static string? ResolveScript(RepositoryIndex index, string from, string src) => ResolveScripts(index, from, src).FirstOrDefault();

    private static List<string> ResolveScripts(RepositoryIndex index, string from, string src)
    {
        string clean = src.Split('?')[0].TrimStart('~').TrimStart('/');
        string extension = clean.EndsWith(".css", StringComparison.OrdinalIgnoreCase) ? ".css" : ".js";
        if (clean.Length == 0 || clean.StartsWith("http", StringComparison.OrdinalIgnoreCase) || clean.StartsWith("//", StringComparison.Ordinal))
        {
            return [];
        }

        if (clean.Contains('*', StringComparison.Ordinal))
        {
            string pattern = "wwwroot/" + clean;
            return Lookups.For(index).Globs.GetOrAdd(pattern, _ =>
                [.. index.AllPaths.Where(p => p.EndsWith(extension, StringComparison.OrdinalIgnoreCase) && Analysis.PathPattern.Matches("**/" + pattern, p))]);
        }

        List<string> candidates = Lookups.For(index).UnderWwwroot(clean);
        if (candidates.Count > 0)
        {
            return [.. candidates.OrderByDescending(c => CommonPrefix(c, from)).Take(1)];
        }

        // Not in the repository: build output. A bundle or compile config names its sources; failing that, the one Sass
        // or Less entry stylesheet of the same name ("css/orders.css" from "Styles/orders.scss") is its source.
        (string Output, List<string> Inputs, string Config, int Line) built = BuildOutputs(index).Where(o => o.Output.EndsWith("wwwroot/" + clean, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(o => CommonPrefix(o.Output, from)).FirstOrDefault();
        if (built.Output is not null)
        {
            return built.Inputs;
        }

        if (extension == ".css")
        {
            string stem = Path.GetFileNameWithoutExtension(clean);
            List<StyleFile> sources = index.Styles.Values.Where(s => !s.IsPartial && StyleSources.Contains(Path.GetExtension(s.Path).ToLowerInvariant())
                && Path.GetFileNameWithoutExtension(s.Path).Equals(stem, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
            if (sources is [var only])
            {
                return [only.Path];
            }
        }

        return [];
    }

    /// <summary>
    /// A module specifier from <paramref name="from"/>: "./x.js" and "../x" resolve against the importing file's
    /// folder (as a browser resolves them against the module's URL), "/js/x.js" under wwwroot. Without an extension,
    /// ".js", ".mjs" and "/index.js" are tried, as bundlers do. Nothing found means no link.
    /// </summary>
    private static string? ResolveImport(RepositoryIndex index, string from, string spec)
    {
        string clean = spec.Split('?', '#')[0];
        string[] Candidates(string basePath) => Path.GetExtension(basePath).Length > 0 && !basePath.EndsWith('/')
            ? [basePath, basePath + ".js"]
            : [basePath + ".js", basePath + ".mjs", basePath.TrimEnd('/') + "/index.js"];

        if (clean.StartsWith('/'))
        {
            return Candidates(clean.TrimStart('/')).Select(c => Lookups.For(index).UnderWwwroot(c).OrderByDescending(p => CommonPrefix(p, from)).FirstOrDefault()).FirstOrDefault(p => p is not null);
        }

        return Join(Path.GetDirectoryName(from)?.Replace('\\', '/') ?? "", clean) is { } joined
            ? Candidates(joined + (clean.EndsWith('/') ? "/" : "")).FirstOrDefault(index.AllPaths.Contains)
            : null;
    }

    private static PageRoute? ResolvePage(List<PageRoute> pages, string from, string page)
    {
        string? area = AreaOf(from);
        string route;
        if (page.StartsWith('/'))
        {
            route = (area is null ? "" : "/" + area) + page;
        }
        else
        {
            // "./Details" or "Details": relative to the current page's folder.
            Dictionary<string, PageRoute> byView = PageLookup.For(pages).ByView;
            string current = byView.GetValueOrDefault(from)?.Route ?? "/";
            string folder = current.Contains('/', StringComparison.Ordinal) ? current[..current.LastIndexOf('/')] : "";
            string fromFile = Path.GetFileNameWithoutExtension(from);
            if (fromFile == "Index" && byView.ContainsKey(from))
            {
                folder = current;
            }

            route = folder + "/" + page.TrimStart('.', '/');
        }

        route = route.Replace("/Index", "", StringComparison.Ordinal);
        return PageLookup.For(pages).ByRoute.GetValueOrDefault(route.Length == 0 ? "/" : route);
    }

    private static IEnumerable<string> HandlerMembers(CSharpFile pageModel, string handler, string? verb)
    {
        foreach (TypeInfo type in pageModel.Types)
        {
            foreach (MemberInfo member in type.Members.Where(m => IsHandler(m.Name)))
            {
                (string v, string n) = HandlerParts(member.Name);
                if (n.Equals(handler, StringComparison.OrdinalIgnoreCase) && (verb is null || v == verb))
                {
                    yield return $"{pageModel.Path}::{type.SimpleName}.{member.Name}";
                }
            }
        }
    }

    // ---------------------------------------------------------------- scripts

    private static void ScriptLinks(RepositoryIndex index, List<PageRoute> pages, List<Link> links)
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
        List<Link> imports = new List<Link>();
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
    private static Dictionary<string, List<(PageRoute Page, string Member)>> HandlersByName(RepositoryIndex index, List<PageRoute> pages)
    {
        Dictionary<string, List<(PageRoute, string)>> found = new Dictionary<string, List<(PageRoute, string)>>(StringComparer.OrdinalIgnoreCase);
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
        Dictionary<string, List<string>> definers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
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
        Queue<string> queue = new Queue<string>(siteWide);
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
            HashSet<string> linked = new HashSet<string>(StringComparer.Ordinal);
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
        List<string> pages = new List<string>();
        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        Queue<string> queue = new Queue<string>();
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

    private static void ResolveAjax(RepositoryIndex index, List<PageRoute> pages, string ownerPage, MarkupRef url, List<Link> links, string from)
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

    // ---------------------------------------------------------------- styles and build outputs

    private static readonly string[] StyleSources = [".scss", ".sass", ".less"];

    private static readonly string[] SassExtensions = [".scss", ".sass", ".css"];

    /// <summary>
    /// Stylesheet imports (<c>@use</c>, <c>@forward</c>, <c>@import</c>) resolved as Sass resolves them; a <c>.css</c>
    /// compiled from the <c>.scss</c> or <c>.less</c> of the same name beside it; and <c>#id</c> selectors, which
    /// suggest the one view declaring the id but never pull a stylesheet into its slice (a stylesheet styles many pages).
    /// </summary>
    private static void StyleLinks(RepositoryIndex index, List<Link> links)
    {
        Dictionary<string, List<string>>? ids = null;
        foreach (StyleFile style in index.Styles.Values)
        {
            string name = Path.GetFileName(style.Path);
            foreach (MarkupRef import in style.Imports)
            {
                if (ResolveStyleImport(index, style, import.Value) is { } target && target != style.Path)
                {
                    links.Add(new Link(style.Path, target, EdgeKind.Imports, $"`{name}` imports `{Path.GetFileName(target)}`", import.Line));
                }
            }

            // site.css beside site.scss: the .css is that source's output.
            string extension = Path.GetExtension(style.Path);
            if (extension.Equals(".css", StringComparison.OrdinalIgnoreCase))
            {
                string stem = style.Path[..^extension.Length];
                foreach (string source in StyleSources.Select(e => stem + e).Where(index.Styles.ContainsKey))
                {
                    links.Add(new Link(style.Path, source, EdgeKind.BuiltFrom, $"`{name}` is compiled from `{Path.GetFileName(source)}` beside it"));
                }
            }

            if (style.IdSelectors.Count > 0)
            {
                ids ??= index.Razor.Values.SelectMany(v => v.Ids.Select(i => (i.Value, v.Path))).GroupBy(x => x.Value, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.Select(x => x.Path).Distinct(StringComparer.Ordinal).Take(2).ToList(), StringComparer.Ordinal);
                foreach (MarkupRef selector in style.IdSelectors.DistinctBy(s => s.Value))
                {
                    if (ids.GetValueOrDefault(selector.Value) is [var view])
                    {
                        links.Add(new Link(style.Path, view, EdgeKind.Possible, $"`{name}` styles `#{selector.Value}`, declared only in `{Path.GetFileName(view)}`", selector.Line));
                    }
                }
            }
        }
    }

    /// <summary>
    /// A stylesheet import: relative to the importing file, then (for "/x" or "~/x") under wwwroot. Sass tries the
    /// partial "_name", the extensions it knows and a folder's "_index"; Less and CSS try the name and ".less"/".css".
    /// </summary>
    private static string? ResolveStyleImport(RepositoryIndex index, StyleFile from, string spec)
    {
        string clean = spec.Split('?', '#')[0].Replace('\\', '/');
        if (clean.StartsWith('~') && !clean.StartsWith("~/", StringComparison.Ordinal))
        {
            return null; // webpack's "~package": a node_modules import.
        }

        bool rooted = clean.StartsWith('/') || clean.StartsWith("~/", StringComparison.Ordinal);
        string? basePath = rooted ? clean.TrimStart('~', '/') : Join(Path.GetDirectoryName(from.Path)?.Replace('\\', '/') ?? "", clean);
        if (basePath is null)
        {
            return null;
        }

        string folder = basePath.Contains('/', StringComparison.Ordinal) ? basePath[..(basePath.LastIndexOf('/') + 1)] : "";
        string file = basePath[folder.Length..];
        List<string> candidates = new List<string>();
        bool hasExtension = Path.GetExtension(file).ToLowerInvariant() is ".css" or ".scss" or ".sass" or ".less";
        if (from.IsSass)
        {
            string[] stems = hasExtension ? [file] : SassExtensions.Select(e => file + e).ToArray();
            foreach (string stem in stems)
            {
                candidates.Add(folder + "_" + stem);
                candidates.Add(folder + stem);
            }

            if (!hasExtension)
            {
                candidates.AddRange([basePath + "/_index.scss", basePath + "/index.scss", basePath + "/_index.sass", basePath + "/index.sass"]);
            }
        }
        else
        {
            candidates.Add(basePath);
            if (!hasExtension)
            {
                candidates.Add(basePath + Path.GetExtension(from.Path));
            }
        }

        return rooted
            ? candidates.Select(c => Lookups.For(index).UnderWwwroot(c).OrderByDescending(p => CommonPrefix(p, from.Path)).FirstOrDefault()).FirstOrDefault(p => p is not null)
            : candidates.FirstOrDefault(index.AllPaths.Contains);
    }

    /// <summary>"a/b" + "../c/d" → "a/c/d"; null if it climbs above the root.</summary>
    private static string? Join(string folder, string relative)
    {
        List<string> parts = new List<string>(folder.Length == 0 ? [] : folder.Split('/'));
        foreach (string part in relative.Split('/'))
        {
            if (part == "..")
            {
                if (parts.Count == 0)
                {
                    return null;
                }

                parts.RemoveAt(parts.Count - 1);
            }
            else if (part is not ("." or ""))
            {
                parts.Add(part);
            }
        }

        return string.Join('/', parts);
    }

    /// <summary>Each output of a bundleconfig.json or compilerconfig.json is built from its inputs (globs expanded).</summary>
    private static void BuildLinks(RepositoryIndex index, List<Link> links)
    {
        foreach ((string output, List<string> inputs, string config, int line) in BuildOutputs(index))
        {
            foreach (string input in inputs.Where(i => i != output))
            {
                links.Add(new Link(output, input, EdgeKind.BuiltFrom, $"`{Path.GetFileName(output)}` is built from `{Path.GetFileName(input)}` (`{Path.GetFileName(config)}`)", line));
            }
        }
    }

    /// <summary>Every output named in a build config with its inputs as repository paths; outputs need not exist.</summary>
    private static List<(string Output, List<string> Inputs, string Config, int Line)> BuildOutputs(RepositoryIndex index) => Lookups.For(index).BuildOutputs(() =>
    {
        List<(string, List<string>, string, int)> found = new List<(string, List<string>, string, int)>();
        foreach (BuildConfigFile config in index.BuildConfigs.Values)
        {
            string folder = Path.GetDirectoryName(config.Path)?.Replace('\\', '/') ?? "";
            foreach (BuildOutput output in config.Outputs)
            {
                if (Join(folder, output.Output) is not { } outputPath)
                {
                    continue;
                }

                List<string> inputs = new List<string>();
                foreach (string input in output.Inputs.Where(i => !i.StartsWith('!')))
                {
                    if (Join(folder, input) is not { } inputPath)
                    {
                        continue;
                    }

                    if (inputPath.Contains('*', StringComparison.Ordinal))
                    {
                        inputs.AddRange(index.AllPaths.Where(p => Analysis.PathPattern.Matches(inputPath, p)).Order(StringComparer.Ordinal));
                    }
                    else if (index.AllPaths.Contains(inputPath))
                    {
                        inputs.Add(inputPath);
                    }
                }

                found.Add((outputPath, inputs.Distinct(StringComparer.Ordinal).ToList(), config.Path, output.Line));
            }
        }

        return found;
    });

    /// <summary>
    /// A view's collocated files: <c>Edit.cshtml.js</c> (JavaScript collocation) and <c>Edit.cshtml.css</c> (CSS
    /// isolation, or its <c>.scss</c> source) belong to <c>Edit.cshtml</c> by name. A layout's are site-wide.
    /// </summary>
    private static void CollocatedLinks(RepositoryIndex index, List<Link> links)
    {
        foreach (string path in index.Scripts.Keys.Concat(index.Styles.Keys))
        {
            string extension = Path.GetExtension(path);
            string view = path[..^extension.Length];
            if (!view.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase) || !index.Razor.TryGetValue(view, out RazorFile? razor))
            {
                continue;
            }

            string what = index.Scripts.ContainsKey(path) ? "collocated script" : "scoped styles";
            links.Add(new Link(view, path, razor.IsLayout ? EdgeKind.SiteWide : EdgeKind.Script, $"`{Path.GetFileName(view)}` has its {what} in `{Path.GetFileName(path)}`"));
        }
    }

    // ---------------------------------------------------------------- WebForms

    private static void WebFormsLinks(RepositoryIndex index, WebFormsFile form, List<Link> links)
    {
        string name = Path.GetFileName(form.Path);
        Lookups lookups = Lookups.For(index);

        // CodeBehind="Default.aspx.cs" is beside the page: another folder's Default.aspx.cs is never it.
        string? codeBehind = form.CodeBehind is { } cb && ResolveVirtual(index, form.Path, cb) is { } found && index.CSharp.ContainsKey(found)
            ? found
            : index.CSharp.ContainsKey(form.Path + ".cs") ? form.Path + ".cs" : null;
        if (codeBehind is not null)
        {
            links.Add(new Link(form.Path, codeBehind, EdgeKind.PageModel, $"`{name}` has its code-behind in `{Path.GetFileName(codeBehind)}`"));
            links.Add(new Link(codeBehind, form.Path, EdgeKind.PageModel, $"`{Path.GetFileName(codeBehind)}` is the code-behind of `{name}`"));
            if (lookups.PathAt(codeBehind[..^".cs".Length] + ".designer.cs") is { } d)
            {
                links.Add(new Link(form.Path, d, EdgeKind.PageModel, $"`{name}` has its designer file `{Path.GetFileName(d)}`"));
            }
        }

        if (form.MasterPage is { } master && ResolveVirtual(index, form.Path, master) is { } masterPath && masterPath != form.Path)
        {
            links.Add(new Link(form.Path, masterPath, EdgeKind.Layout, $"`{name}` uses master page `{Path.GetFileName(masterPath)}`", form.MasterPageLine));
        }

        foreach (MarkupRef register in form.Registers)
        {
            if (ResolveVirtual(index, form.Path, register.Value) is { } target && index.WebForms.ContainsKey(target))
            {
                links.Add(new Link(form.Path, target, EdgeKind.Partial, $"`{name}` registers control `{Path.GetFileName(target)}`", register.Line));
            }
        }

        foreach (MarkupRef script in form.Scripts)
        {
            if (ResolveVirtual(index, form.Path, script.Value) is { } target)
            {
                links.Add(new Link(form.Path, target, form.Path.EndsWith(".master", StringComparison.OrdinalIgnoreCase) ? EdgeKind.SiteWide : EdgeKind.Script,
                    $"`{name}` loads `{Path.GetFileName(target)}`", script.Line));
            }
        }
    }

    /// <summary>
    /// A WebForms path as ASP.NET reads it, without knowing the application root: "~/Controls/Header.ascx" and
    /// "/Scripts/app.js" end with that path under some folder (the one in the page's own project when two match);
    /// "Header.ascx" and "../js/app.js" are relative to the page's folder. A file whose name merely ends the same way
    /// ("PageHeader.ascx") never matches. Query strings and absolute URLs are ignored.
    /// </summary>
    private static string? ResolveVirtual(RepositoryIndex index, string from, string reference)
    {
        string clean = reference.Split('?', '#')[0].Trim().Replace('\\', '/');
        if (clean.Length == 0 || clean.Contains("://", StringComparison.Ordinal) || clean.StartsWith("//", StringComparison.Ordinal) || clean.Contains("<%", StringComparison.Ordinal))
        {
            return null;
        }

        Lookups lookups = Lookups.For(index);
        if (clean.StartsWith('~') || clean.StartsWith('/'))
        {
            string suffix = "/" + clean.TrimStart('~', '/');
            List<string> matches = lookups.PathsNamed(Path.GetFileName(clean)).Where(p => ("/" + p).EndsWith(suffix, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count <= 1)
            {
                return matches.FirstOrDefault();
            }

            int best = matches.Max(m => CommonPrefix(m, from));
            List<string> closest = matches.Where(m => CommonPrefix(m, from) == best).ToList();
            return closest.Count == 1 ? closest[0] : null;
        }

        string dir = Path.GetDirectoryName(from)?.Replace('\\', '/') ?? "";
        return lookups.PathAt(Normalize(dir.Length == 0 ? clean : dir + "/" + clean));
    }

    private static int CommonPrefix(string a, string b)
    {
        int i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i])
        {
            i++;
        }

        return i;
    }

    /// <summary>
    /// Name resolution without a compiler: a simple name resolves to the one declared type the file can see, by its own
    /// namespace, its usings (global ones included), and its namespace's parents. Two candidates left means unresolved.
    /// </summary>
    internal sealed class Names(RepositoryIndex index)
    {
        private readonly Dictionary<(string, string, bool), TypeInfo?> _cache = [];
        private readonly Dictionary<string, HashSet<string>> _visible = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<TypeInfo>> _implementations = new(StringComparer.Ordinal);
        private ILookup<string, TypeInfo>? _byBaseName;
        private readonly Dictionary<string, (string, List<string>)> _razorScopes = new(StringComparer.Ordinal);
        private Dictionary<string, List<TypeInfo>>? _bySuffix;

        /// <summary>
        /// Types whose qualified name is <paramref name="name"/> or ends with "." + <paramref name="name"/>, in index
        /// order. Every dotted suffix is indexed once; scanning each simple name's candidates per view was quadratic
        /// when every page's model is called IndexModel.
        /// </summary>
        public List<TypeInfo> QualifiedSuffix(string name)
        {
            if (_bySuffix is null)
            {
                Dictionary<string, List<TypeInfo>> map = new Dictionary<string, List<TypeInfo>>(StringComparer.Ordinal);
                foreach (TypeInfo type in Index.Types)
                {
                    string qualified = type.QualifiedName;
                    for (int at = 0; at >= 0; at = qualified.IndexOf('.', at) is var dot and >= 0 ? dot + 1 : -1)
                    {
                        string suffix = qualified[at..];
                        if (!map.TryGetValue(suffix, out List<TypeInfo>? list))
                        {
                            map[suffix] = list = [];
                        }

                        if (list.Count == 0 || !ReferenceEquals(list[^1], type))
                        {
                            list.Add(type);
                        }
                    }
                }

                _bySuffix = map;
            }

            return _bySuffix.GetValueOrDefault(name) ?? [];
        }

        public RepositoryIndex Index { get; } = index;

        /// <summary>
        /// One entry per type: a partial class declared across several files is one type, not several candidates that
        /// make its name ambiguous. The part in the file named after the type stands for it, else the first.
        /// </summary>
        private static IReadOnlyList<TypeInfo> Whole(IReadOnlyList<TypeInfo> declarations)
        {
            if (declarations.Count <= 1 || declarations.Select(d => d.QualifiedName).Distinct(StringComparer.Ordinal).Count() == declarations.Count)
            {
                return declarations;
            }

            return [.. declarations.GroupBy(d => d.QualifiedName, StringComparer.Ordinal)
                .Select(g => g.FirstOrDefault(d => Path.GetFileName(d.Path).Split('.')[0] == d.SimpleName) ?? g.First())];
        }

        /// <summary>Every file that declares part of this type: the one resolved to, then the others.</summary>
        public IEnumerable<TypeInfo> Parts(TypeInfo type)
        {
            yield return type;
            foreach (TypeInfo other in Index.Named(type.SimpleName))
            {
                if (other.QualifiedName == type.QualifiedName && other.Path != type.Path)
                {
                    yield return other;
                }
            }
        }

        public TypeInfo? Resolve(TypeRef reference, CSharpFile file)
        {
            if (reference.Qualifier is { } qualifier)
            {
                string full = $"{qualifier}.{reference.Name}";
                return Index.Named(reference.Name).FirstOrDefault(t => t.QualifiedName == full || t.QualifiedName.EndsWith("." + full, StringComparison.Ordinal) || t.Name == full);
            }

            return ResolveSimple(reference.Name, file);
        }

        /// <summary>
        /// Classes and records implementing <paramref name="contract"/>. Indexed by base-type name once, then cached per
        /// contract: scanning every type for each injected interface was quadratic on a large repository.
        /// </summary>
        public List<TypeInfo> Implementations(TypeInfo contract)
        {
            if (_implementations.TryGetValue(contract.QualifiedName, out List<TypeInfo>? known))
            {
                return known;
            }

            _byBaseName ??= Index.Types.Where(t => !t.IsInterface && t.Kind is "class" or "record")
                .SelectMany(t => t.BaseTypes.Select(b => (b.Name, Type: t)))
                .ToLookup(x => x.Name, x => x.Type, StringComparer.Ordinal);
            List<TypeInfo> found = _byBaseName[contract.SimpleName].Distinct()
                .Where(t => t.BaseTypes.Any(b => b.Name == contract.SimpleName && Resolve(b, Index.CSharp[t.Path]) is { } resolved && resolved.QualifiedName == contract.QualifiedName))
                .DistinctBy(t => t.QualifiedName)
                .ToList();
            _implementations[contract.QualifiedName] = found;
            return found;
        }

        /// <summary>A type written where only a type can stand (a constructor parameter, a base type, a DbSet's entity).</summary>
        public TypeInfo? ResolveSimple(string name, CSharpFile file) => ResolveSimple(name, file, null);

        /// <summary>
        /// With <paramref name="written"/> (the names used around it), the name is any identifier in a body, so it only
        /// resolves to a type the file can see: `Activity.Current` is not the repository's `Activity` entity unless its
        /// namespace is the file's own, imported, or written out before it.
        /// </summary>
        public TypeInfo? ResolveSimple(string name, CSharpFile file, IReadOnlySet<string>? written)
        {
            bool strict = written is not null;
            if (_cache.TryGetValue((file.Path, name, strict), out TypeInfo? cached))
            {
                return cached;
            }

            IReadOnlyList<TypeInfo> candidates = Whole(Index.Named(name));
            TypeInfo? resolved = Pick(candidates, file.Path, file.Namespace, file.Usings.Concat(Index.GlobalUsings));
            if (resolved is not null && strict && candidates.Count == 1 && !Sees(file, resolved, written!))
            {
                resolved = null;
            }

            // The qualifier check reads the names around it, which differ per member: only what doesn't depend on them is cached.
            if (resolved is not null || candidates.Count != 1)
            {
                _cache[(file.Path, name, strict)] = resolved;
            }

            return resolved;
        }

        private bool Sees(CSharpFile file, TypeInfo type, IReadOnlySet<string> written)
        {
            if (type.Path == file.Path || type.Namespace.Length == 0)
            {
                return true;
            }

            if (!_visible.TryGetValue(file.Path, out HashSet<string>? visible))
            {
                visible = file.Usings.Concat(Index.GlobalUsings).ToHashSet(StringComparer.Ordinal);
                for (string parent = file.Namespace; parent.Length > 0; parent = parent.Contains('.', StringComparison.Ordinal) ? parent[..parent.LastIndexOf('.')] : "")
                {
                    visible.Add(parent);
                }

                _visible[file.Path] = visible;
            }

            if (visible.Contains(type.Namespace))
            {
                return true;
            }

            // Partly qualified: `Models.Order` from namespace `Shop.Web` names `Shop.Web.Models.Order`, and a fully
            // written-out `Shop.Web.Models.Order` names it from anywhere.
            string[] segments = type.Namespace.Split('.');
            for (int keep = segments.Length - 1; keep >= 0; keep--)
            {
                string prefix = string.Join('.', segments[..keep]);
                if ((keep == 0 || visible.Contains(prefix)) && segments[keep..].All(written.Contains))
                {
                    return true;
                }
            }

            return false;
        }

        public TypeInfo? ResolveRazorModel(string name, RazorFile view)
        {
            string clean = name.Split('<')[0].Trim();
            if (clean.Contains('.', StringComparison.Ordinal))
            {
                string simple = clean[(clean.LastIndexOf('.') + 1)..];
                List<TypeInfo> exact = OneTypeEach(QualifiedSuffix(clean));
                if (exact.Count == 1)
                {
                    return exact[0];
                }

                clean = simple;
            }

            (string ns, List<string> usings) = RazorScope(view);
            return Pick(OneTypeEach(Index.Named(clean)), view.Path, ns, usings);
        }

        /// <summary>
        /// The types a view's <c>@model</c> names: the type itself, or what a wrapper holds
        /// (<c>IReadOnlyList&lt;OrderLine&gt;</c> → <c>OrderLine</c>); each resolved as
        /// <see cref="ResolveRazorModel"/> does.
        /// </summary>
        public List<TypeInfo> ResolveRazorModelTypes(string name, RazorFile view)
        {
            if (ResolveRazorModel(name, view) is { } whole)
            {
                return [whole];
            }

            return [.. Regex.Matches(name, @"[A-Za-z_][\w\.]*").Skip(1).Select(m => ResolveRazorModel(m.Value, view)).OfType<TypeInfo>().DistinctBy(t => t.QualifiedName)];
        }

        /// <summary>
        /// The namespace Razor compiles a view into and the usings it sees: the nearest <c>@namespace</c> (its own, else
        /// a <c>_ViewImports</c>'s) plus the folders between that file and the view, as Razor does
        /// ("Shop.Web.Pages" + Pages/Orders/Details.cshtml → "Shop.Web.Pages.Orders"), and every
        /// <c>_ViewImports</c> up the folder chain's usings. Cached per view.
        /// </summary>
        public (string Namespace, List<string> Usings) RazorScope(RazorFile view)
        {
            if (_razorScopes.TryGetValue(view.Path, out (string, List<string>) known))
            {
                return known;
            }

            List<string> usings = new List<string>(view.Usings);
            string? ns = view.Namespace;
            List<string> imports = Lookups.For(Index).AppliesTo(view.Path, "_ViewImports.cshtml");
            for (int i = imports.Count - 1; i >= 0; i--)
            {
                if (!Index.Razor.TryGetValue(imports[i], out RazorFile? file))
                {
                    continue;
                }

                usings.AddRange(file.Usings);
                if (ns is null && file.Namespace is { } declared)
                {
                    string from = Path.GetDirectoryName(file.Path)?.Replace('\\', '/') ?? "";
                    string to = Path.GetDirectoryName(view.Path)?.Replace('\\', '/') ?? "";
                    string rest = to.Length > from.Length ? to[(from.Length == 0 ? 0 : from.Length + 1)..] : "";
                    ns = rest.Length == 0 ? declared : declared + "." + rest.Replace('/', '.');
                }
            }

            return _razorScopes[view.Path] = (ns ?? "", usings);
        }

        /// <summary>
        /// A partial class declared in two files is one type: keep the declaration in a page's own code-behind
        /// (Detail.cshtml.cs, not Detail.Compose.cshtml.cs), else the first.
        /// </summary>
        private List<TypeInfo> OneTypeEach(IReadOnlyList<TypeInfo> candidates) =>
            candidates.Count <= 1
                ? [.. candidates]
                : [.. candidates.GroupBy(c => c.QualifiedName, StringComparer.Ordinal)
                    .Select(g => g.FirstOrDefault(c => c.Path.EndsWith(".cshtml.cs", StringComparison.Ordinal) && Index.Razor.ContainsKey(c.Path[..^3])) ?? g.First())];

        private static TypeInfo? Pick(IReadOnlyList<TypeInfo> candidates, string path, string ns, IEnumerable<string> usings)
        {
            if (candidates.Count <= 1)
            {
                return candidates.Count == 1 ? candidates[0] : null;
            }

            // The file's own type, then its namespace, then what it imports, then the namespace's parents.
            List<TypeInfo> sameFile = candidates.Where(c => c.Path == path).ToList();
            if (sameFile.Count == 1)
            {
                return sameFile[0];
            }

            List<TypeInfo> sameNamespace = candidates.Where(c => c.Namespace == ns).ToList();
            if (sameNamespace.Count == 1)
            {
                return sameNamespace[0];
            }

            HashSet<string> visible = usings.ToHashSet(StringComparer.Ordinal);
            for (string parent = ns; parent.Length > 0; parent = parent.Contains('.', StringComparison.Ordinal) ? parent[..parent.LastIndexOf('.')] : "")
            {
                visible.Add(parent);
            }

            List<TypeInfo> imported = candidates.Where(c => visible.Contains(c.Namespace)).ToList();
            return imported.Count == 1 ? imported[0] : null;
        }
    }

    /// <summary>
    /// Lookups the resolver would otherwise answer by scanning the whole repository once per view, element or script
    /// tag, which made building the graph quadratic on a large repository. One set per index.
    /// </summary>
    private sealed class Lookups
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RepositoryIndex, Lookups> All = [];
        private readonly RepositoryIndex _index;
        private readonly Lock _gate = new();
        private Dictionary<string, List<string>>? _wwwroot;
        private Dictionary<string, List<string>>? _razorByName;
        private Dictionary<string, string>? _razorByPath;
        private Dictionary<string, string>? _byPath;
        private Dictionary<string, List<(string Element, TypeInfo Type)>>? _attributeHelpers;
        private Dictionary<string, List<string>>? _byName;

        private Lookups(RepositoryIndex index) => _index = index;

        public static Lookups For(RepositoryIndex index) => All.GetValue(index, i => new Lookups(i));

        public System.Collections.Concurrent.ConcurrentDictionary<string, List<string>> ViewComponents { get; } = new(StringComparer.Ordinal);

        public System.Collections.Concurrent.ConcurrentDictionary<string, TypeInfo?> TagHelpers { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Tag helpers that target attributes, by attribute name (lower case): each <c>[HtmlTargetElement]</c> with an
        /// <c>Attributes = "a, b"</c> list, with the element it requires ("*" for any). Built once.
        /// </summary>
        public Dictionary<string, List<(string Element, TypeInfo Type)>> AttributeTagHelpers()
        {
            lock (_gate)
            {
                if (_attributeHelpers is not null)
                {
                    return _attributeHelpers;
                }

                Dictionary<string, List<(string, TypeInfo)>> map = new Dictionary<string, List<(string, TypeInfo)>>(StringComparer.Ordinal);
                foreach (TypeInfo type in _index.Types.Where(t => !t.IsInterface))
                {
                    foreach (string attribute in type.AttributeText.Where(a => a.StartsWith("HtmlTargetElement", StringComparison.Ordinal)))
                    {
                        Match names = Regex.Match(attribute, @"Attributes\s*=\s*""(?<a>[^""]+)""");
                        if (!names.Success)
                        {
                            continue;
                        }

                        string tag = Regex.Match(attribute, @"^HtmlTargetElement\s*\(\s*""(?<t>[^""]+)""") is { Success: true } t ? t.Groups["t"].Value.ToLowerInvariant() : "*";

                        // "date-picker, [data-mask], asp-format" → names; a selector's value part ("[x=y]") is dropped.
                        foreach (string raw in names.Groups["a"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            string attr = raw.Trim('[', ']').Split('=', '^', '$')[0].Trim().ToLowerInvariant();
                            if (attr.Length == 0)
                            {
                                continue;
                            }

                            if (!map.TryGetValue(attr, out List<(string, TypeInfo)>? list))
                            {
                                map[attr] = list = [];
                            }

                            list.Add((tag, type));
                        }
                    }
                }

                return _attributeHelpers = map;
            }
        }

        public System.Collections.Concurrent.ConcurrentDictionary<string, List<string>> Globs { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Any file at this path (case-insensitive), as the index spells it.</summary>
        public string? PathAt(string path)
        {
            lock (_gate)
            {
                _byPath ??= _index.AllPaths.GroupBy(p => p, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            }

            return _byPath.GetValueOrDefault(path);
        }

        /// <summary>Every file with this file name (case-insensitive), in the index's order.</summary>
        public List<string> PathsNamed(string fileName)
        {
            lock (_gate)
            {
                _byName ??= _index.AllPaths.GroupBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            }

            return _byName.GetValueOrDefault(fileName) ?? [];
        }

        /// <summary>The Razor view at this path (case-insensitive), as the index spells it.</summary>
        public string? RazorAt(string path)
        {
            lock (_gate)
            {
                _razorByPath ??= _index.Razor.Keys.GroupBy(p => p, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            }

            return _razorByPath.GetValueOrDefault(path);
        }

        /// <summary>
        /// The <paramref name="fileName"/> files (<c>_ViewImports.cshtml</c>, <c>_ViewStart.cshtml</c>) in the folders at or
        /// above <paramref name="view"/>'s, outermost first: the order Razor applies them.
        /// </summary>
        public List<string> AppliesTo(string view, string fileName)
        {
            List<string> found = new List<string>();
            string dir = Path.GetDirectoryName(view)?.Replace('\\', '/') ?? "";
            while (true)
            {
                if (RazorAt(dir.Length == 0 ? fileName : dir + "/" + fileName) is { } file && file != view)
                {
                    found.Add(file);
                }

                if (dir.Length == 0)
                {
                    break;
                }

                dir = dir.Contains('/', StringComparison.Ordinal) ? dir[..dir.LastIndexOf('/')] : "";
            }

            found.Reverse();
            return found;
        }

        private List<(string Output, List<string> Inputs, string Config, int Line)>? _buildOutputs;

        public List<(string Output, List<string> Inputs, string Config, int Line)> BuildOutputs(Func<List<(string, List<string>, string, int)>> build)
        {
            lock (_gate)
            {
                return _buildOutputs ??= build();
            }
        }

        /// <summary>Razor views with this file name (case-insensitive), in the index's order.</summary>
        public List<string> RazorNamed(string fileName)
        {
            lock (_gate)
            {
                _razorByName ??= _index.Razor.Keys.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key!, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            }

            return [.. _razorByName.GetValueOrDefault(fileName) ?? []];
        }

        /// <summary>Paths ending in "wwwroot/" + <paramref name="relative"/> (case-insensitive), in the index's order.</summary>
        public List<string> UnderWwwroot(string relative)
        {
            lock (_gate)
            {
                _wwwroot ??= BuildWwwroot(_index);
            }

            return _wwwroot.GetValueOrDefault(relative) ?? [];
        }

        private static Dictionary<string, List<string>> BuildWwwroot(RepositoryIndex index)
        {
            const string Root = "wwwroot/";
            Dictionary<string, List<string>> map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in index.AllPaths)
            {
                for (int at = path.IndexOf(Root, StringComparison.OrdinalIgnoreCase); at >= 0; at = path.IndexOf(Root, at + 1, StringComparison.OrdinalIgnoreCase))
                {
                    string key = path[(at + Root.Length)..];
                    if (!map.TryGetValue(key, out List<string>? list))
                    {
                        map[key] = list = [];
                    }

                    if (!list.Contains(path))
                    {
                        list.Add(path);
                    }
                }
            }

            return map;
        }
    }

    /// <summary>Pages by route (case-insensitive; the first wins, as a list scan did) and by view.</summary>
    private sealed class PageLookup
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
}
