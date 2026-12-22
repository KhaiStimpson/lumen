using System.Globalization;
using System.Text.RegularExpressions;
using Lumen.Code.Slicing.Links;
using Lumen.Domain;

namespace Lumen.Code.Slicing;

public static partial class Slicer
{
    private sealed record Seed(string Key, string Title, SeedKind? Kind, IReadOnlyList<string> Files, string Why)
    {
        /// <summary>Member nodes growth starts from besides the files (a minimal API's route).</summary>
        public IReadOnlyList<string> Nodes { get; init; } = [];

        /// <summary>For a page: the C# files whose changed endpoints only it calls. They are its own with all they use, whoever calls the rest of them.</summary>
        public HashSet<string> Whole { get; init; } = new(StringComparer.Ordinal);
    }

    private static List<Seed> Seeds(RepositoryIndex index, IReadOnlyList<ChangedFileFacts> changes)
    {
        Dictionary<string, Seed> seeds = new(StringComparer.Ordinal);
        foreach (ChangedFileFacts change in changes)
        {
            string path = change.Path;
            if (SeedFor(index, path) is { } seed)
            {
                seeds.TryAdd(seed.Key, seed);
                continue;
            }

            // Minimal-API routes whose lines changed: one slice per file that maps them.
            if (index.CSharp.TryGetValue(path, out CSharpFile? cs) && cs.MinimalApis.Where(r => change.ChangedHeadLines.Contains(r.Line)).Select(r => r.Route).Distinct().ToList() is { Count: > 0 } routes)
            {
                string title = routes.Count == 1 ? "Endpoint " + routes[0] : "Endpoints · " + Path.GetFileName(path);
                seeds.TryAdd($"{path}#endpoints", new Seed($"{path}#endpoints", title, SeedKind.MinimalApi, [path], "minimal API " + string.Join(", ", routes.Select(r => $"`{r}`"))));
            }
        }

        return [.. seeds.Values.OrderBy(s => s.Title, StringComparer.Ordinal).ThenBy(s => s.Key, StringComparer.Ordinal)];
    }

    /// <summary>The entry point a file is (or is the code-behind of): a Razor or WebForms page, a controller, a hosted service, middleware, a filter.</summary>
    private static Seed? SeedFor(RepositoryIndex index, string path)
    {
        if (path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".cshtml.cs", StringComparison.OrdinalIgnoreCase))
        {
            string view = path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? path[..^3] : path;
            if (!index.Razor.TryGetValue(view, out RazorFile? razor) || razor.PageRoute is null)
            {
                return null;
            }

            string title = PageTitle(view);
            return new Seed(view, title, SeedKind.RazorPage, index.CSharp.ContainsKey(view + ".cs") ? [view, view + ".cs"] : [view], $"page `{title.Replace(" / ", "/", StringComparison.Ordinal)}`");
        }

        if (path.EndsWith(".aspx", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".aspx.cs", StringComparison.OrdinalIgnoreCase))
        {
            string page = path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? path[..^3] : path;
            return new Seed(page, Path.GetFileNameWithoutExtension(page), SeedKind.WebFormsPage, index.CSharp.ContainsKey(page + ".cs") ? [page, page + ".cs"] : [page], $"WebForms page `{Path.GetFileName(page)}`");
        }

        if (TestPaths.IsTest(path))
        {
            return null;
        }

        if (index.TypeScript.ContainsKey(path))
        {
            return index.Modules.Pages.TryGetValue(path, out ScriptPage? shown) ? new Seed(path, PageTitle(path, shown), SeedKind.ReactPage, [path], $"page {RoutesOf(shown.Routes.Select(r => r.Route.Path))}") : null;
        }

        if (!index.CSharp.TryGetValue(path, out CSharpFile? cs))
        {
            return null;
        }

        foreach (TypeInfo type in cs.Types.Where(t => t.Kind is "class" or "record"))
        {
            SeedKind? kind = type switch
            {
                _ when type.IsController => SeedKind.ApiController,
                _ when type.DerivesFrom("BackgroundService") || type.DerivesFrom("IHostedService") => SeedKind.HostedService,
                _ when type.DerivesFrom("IMiddleware") || (type.Members.Any(m => m.Name is "Invoke" or "InvokeAsync") && type.Injected.Any(i => i.Name == "RequestDelegate")) => SeedKind.Middleware,
                _ when type.BaseTypes.Any(b => b.Name is "IPageFilter" or "IAsyncPageFilter" or "IActionFilter" or "IAsyncActionFilter" or "IResultFilter" or "IAsyncResultFilter" or "ActionFilterAttribute" or "IExceptionFilter" or "IAsyncExceptionFilter") => SeedKind.Filter,
                _ => (SeedKind?)null,
            };
            if (kind is { } k)
            {
                return new Seed(path, type.SimpleName, k, [path], $"{Describe(k)} `{type.SimpleName}`");
            }
        }

        return null;
    }

    /// <summary>The component's name; the folder's for the many that are called index.</summary>
    private static string PageTitle(string path, ScriptPage page) =>
        page.Title is "index" or TypeScript.Modules.ModuleReader.Default && path.Split('/') is [.., var folder, _] ? folder : page.Title;

    private static string RoutesOf(IEnumerable<string> paths)
    {
        List<string> routes = [.. paths.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(p => $"`{p}`")];
        return routes.Count <= 3 ? string.Join(", ", routes) : string.Create(CultureInfo.InvariantCulture, $"{string.Join(", ", routes.Take(2))} and {routes.Count - 2} more");
    }

    private static string Describe(SeedKind kind) => kind switch
    {
        SeedKind.ApiController => "controller",
        SeedKind.HostedService => "hosted service",
        SeedKind.Middleware => "middleware",
        SeedKind.Filter => "filter",
        _ => "entry point",
    };

    public static string PageTitle(string viewPath)
    {
        string rooted = "/" + viewPath;
        int at = rooted.IndexOf("/Pages/", StringComparison.Ordinal);
        string relative = at < 0 ? Path.GetFileNameWithoutExtension(viewPath) : rooted[(at + "/Pages/".Length)..^".cshtml".Length];
        Match area = System.Text.RegularExpressions.Regex.Match(rooted, "/Areas/(?<a>[^/]+)/");
        string parts = (area.Success ? area.Groups["a"].Value + "/" : "") + relative;
        return string.Join(" / ", parts.Split('/'));
    }

    // Growth

    /// <summary>A page reaches its API through a hook, a client and a wrapper: more files than C# has between a page and its data.</summary>
    private const int TypeScriptDepth = 2;

    private static Dictionary<string, Link?> Grow(LinkGraph graph, IEnumerable<string> starts, Seed? seed, int depthCap, HashSet<string> stops, HashSet<string>? only = null)
    {
        Dictionary<string, Link?> reached = new(StringComparer.Ordinal);
        LinkedList<(string Node, int Depth)> queue = new();
        foreach (string start in starts)
        {
            reached[start] = null;
            queue.AddLast((start, 0));
            foreach (string declaration in graph.Declarations(start))
            {
                reached[declaration] = null;
                queue.AddLast((declaration, 0));
            }
        }

        while (queue.First is { Value: (string node, int depth) })
        {
            queue.RemoveFirst();
            string file = LinkGraph.FileOf(node);
            bool isTypeScript = graph.Index.TypeScript.ContainsKey(file);
            bool isEndpoint = reached[node] is { Kind: EdgeKind.Endpoint } && node != file;
            if (depth >= (isTypeScript ? depthCap * TypeScriptDepth : depthCap)
                || (depth > 0 && ((!isEndpoint && StopsGrowth(graph, node, seed)) || stops.Contains(file) || (only is not null && !only.Contains(file)))))
            {
                continue;
            }

            foreach (Link link in graph.From(node).Where(l => l.MakesMembership && l.Kind != EdgeKind.Tests && l.To.Length > 0))
            {
                string target = LinkGraph.FileOf(link.To);
                if (link.Kind == EdgeKind.Endpoint)
                {
                    // What a client's own statements call (an interceptor that refreshes the token) is behind every page.
                    if (node == file && depth > 0)
                    {
                        continue;
                    }

                    // The API starts anew here, with the one action: the rest of the controller is other pages'.
                    if (reached.TryAdd(link.To, link))
                    {
                        queue.AddLast((link.To, 1));
                    }

                    if (reached.TryAdd(target, link) && seed is not null && seed.Whole.Contains(target))
                    {
                        queue.AddLast((target, 1));
                    }

                    continue;
                }

                if (isTypeScript && target == file)
                {
                    if (reached.TryAdd(link.To, link))
                    {
                        queue.AddFirst((link.To, depth));
                    }

                    continue;
                }

                foreach (string next in new[] { link.To, target }.Distinct(StringComparer.Ordinal))
                {
                    if (reached.TryAdd(next, link))
                    {
                        queue.AddLast((next, depth + 1));
                    }
                }
            }

            // A file's handler members carry what the handlers use: walk them from the file.
            if (node == file)
            {
                foreach (string member in graph.To(node).Where(l => l.From.StartsWith(node + "::", StringComparison.Ordinal)).Select(l => l.From))
                {
                    if (reached.TryAdd(member, null))
                    {
                        queue.AddLast((member, depth));
                    }
                }
            }
        }

        return reached;
    }

    /// <summary>Layouts, view imports, the composition root and other pages are reached but never grown from.</summary>
    private static bool StopsGrowth(LinkGraph graph, string node, Seed? seed)
    {
        string file = LinkGraph.FileOf(node);
        string name = Path.GetFileNameWithoutExtension(file.Replace(".cshtml", "", StringComparison.Ordinal));
        if (SiteWideNames.Any(n => name.StartsWith(n, StringComparison.OrdinalIgnoreCase)) || Path.GetFileName(file) == "Program.cs" || Path.GetFileName(file) == "Startup.cs")
        {
            return true;
        }

        if (graph.Index.TypeScript.ContainsKey(file))
        {
            return !(seed?.Files.Contains(file) ?? false) && (graph.Index.Modules.Pages.ContainsKey(file) || graph.Index.Modules.Routers.Contains(file));
        }

        string view = file.EndsWith(".cshtml.cs", StringComparison.Ordinal) ? file[..^3] : file;
        return !(seed?.Files.Contains(file) ?? false) && graph.Index.Razor.TryGetValue(view, out RazorFile? razor) && razor.PageRoute is not null;
    }
}
