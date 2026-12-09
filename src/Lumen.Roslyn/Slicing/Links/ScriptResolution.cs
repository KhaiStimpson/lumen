using System.Text.RegularExpressions;
using static Lumen.Roslyn.Slicing.Links.BuildOutputLinks;
using static Lumen.Roslyn.Slicing.Links.StyleEdges;
using static Lumen.Roslyn.Slicing.Links.WebFormsEdges;

namespace Lumen.Roslyn.Slicing.Links;

internal static class ScriptResolution
{
    internal static IEnumerable<string> ScriptPaths(string literal) =>
        literal.Contains("<script", StringComparison.OrdinalIgnoreCase)
            ? Regex.Matches(literal, @"src\s*=\s*['""]?(?<src>[^'"" >]+\.js)").Select(m => m.Groups["src"].Value)
            : literal.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ? [literal] : [];

    internal static string? ResolveScript(RepositoryIndex index, string from, string src) => ResolveScripts(index, from, src).FirstOrDefault();

    internal static List<string> ResolveScripts(RepositoryIndex index, string from, string src)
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
    internal static string? ResolveImport(RepositoryIndex index, string from, string spec)
    {
        string clean = spec.Split('?', '#')[0];
        static string[] Candidates(string basePath) => Path.GetExtension(basePath).Length > 0 && !basePath.EndsWith('/')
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
}
