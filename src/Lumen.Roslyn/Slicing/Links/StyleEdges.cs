using static Lumen.Roslyn.Slicing.Links.WebFormsEdges;

namespace Lumen.Roslyn.Slicing.Links;

internal static class StyleEdges
{
    internal static readonly string[] StyleSources = [".scss", ".sass", ".less"];

    private static readonly string[] SassExtensions = [".scss", ".sass", ".css"];

    /// <summary>
    /// Stylesheet imports (<c>@use</c>, <c>@forward</c>, <c>@import</c>) resolved as Sass resolves them; a <c>.css</c>
    /// compiled from the <c>.scss</c> or <c>.less</c> of the same name beside it; and <c>#id</c> selectors, which
    /// suggest the one view declaring the id but never pull a stylesheet into its slice (a stylesheet styles many pages).
    /// </summary>
    internal static void StyleLinks(RepositoryIndex index, List<Link> links)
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
    internal static string? ResolveStyleImport(RepositoryIndex index, StyleFile from, string spec)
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
        List<string> candidates = new();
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
    internal static string? Join(string folder, string relative)
    {
        List<string> parts = new(folder.Length == 0 ? [] : folder.Split('/'));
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
}
