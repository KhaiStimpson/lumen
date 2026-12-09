using static Lumen.Roslyn.Slicing.Links.PageResolution;
using static Lumen.Roslyn.Slicing.Links.StyleEdges;
using static Lumen.Roslyn.Slicing.Links.WebFormsEdges;

namespace Lumen.Roslyn.Slicing.Links;

internal static class ViewResolution
{
    internal static bool IsMvcView(string path) =>
        ("/" + path).Contains("/Views/", StringComparison.Ordinal) && !path.Contains("/Components/", StringComparison.Ordinal)
        && !path.Contains("/DisplayTemplates/", StringComparison.Ordinal) && !path.Contains("/EditorTemplates/", StringComparison.Ordinal);

    /// <summary>"Pages/Orders/Edit.cshtml" and "Pages/_ViewStart.cshtml" → "../_ViewStart.cshtml"; same folder → the file name.</summary>
    internal static string RelativeTo(string from, string to)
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
    internal static string? ResolveView(RepositoryIndex index, string from, string name)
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
    internal static string Normalize(string path)
    {
        List<string> parts = new();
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

    internal static string PageTitle(string viewPath)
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
    internal static string? ResolvePartial(RepositoryIndex index, string from, string name) => ResolveView(index, from, name);

    internal static List<string> ResolveViewComponent(RepositoryIndex index, string name) =>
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

    internal static TypeInfo? ResolveTagHelper(RepositoryIndex index, string element) =>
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
}
