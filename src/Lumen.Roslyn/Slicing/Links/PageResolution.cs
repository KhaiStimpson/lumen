using System.Text.RegularExpressions;
using static Lumen.Roslyn.Slicing.LinkResolver;

namespace Lumen.Roslyn.Slicing.Links;

internal static class PageResolution
{
    internal static List<PageRoute> PageRoutes(RepositoryIndex index)
    {
        List<PageRoute> routes = new();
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

    internal static string? AreaOf(string path)
    {
        Match m = Regex.Match("/" + path.TrimStart('/'), @"/Areas/(?<area>[^/]+)/");
        return m.Success ? m.Groups["area"].Value : null;
    }

    internal static PageRoute? ResolvePage(List<PageRoute> pages, string from, string page)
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

    internal static IEnumerable<string> HandlerMembers(CSharpFile pageModel, string handler, string? verb)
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
}
