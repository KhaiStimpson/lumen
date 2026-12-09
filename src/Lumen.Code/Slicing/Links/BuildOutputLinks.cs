using static Lumen.Code.Slicing.Links.StyleEdges;

namespace Lumen.Code.Slicing.Links;

internal static class BuildOutputLinks
{
    /// <summary>Each output of a bundleconfig.json or compilerconfig.json is built from its inputs (globs expanded).</summary>
    internal static void BuildLinks(RepositoryIndex index, List<Link> links)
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
    internal static List<(string Output, List<string> Inputs, string Config, int Line)> BuildOutputs(RepositoryIndex index) => Lookups.For(index).BuildOutputs(() =>
    {
        List<(string, List<string>, string, int)> found = new();
        foreach (BuildConfigFile config in index.BuildConfigs.Values)
        {
            string folder = Path.GetDirectoryName(config.Path)?.Replace('\\', '/') ?? "";
            foreach (BuildOutput output in config.Outputs)
            {
                if (Join(folder, output.Output) is not { } outputPath)
                {
                    continue;
                }

                List<string> inputs = new();
                foreach (string input in output.Inputs.Where(i => !i.StartsWith('!')))
                {
                    if (Join(folder, input) is not { } inputPath)
                    {
                        continue;
                    }

                    if (inputPath.Contains('*', StringComparison.Ordinal))
                    {
                        inputs.AddRange(index.AllPaths.Where(p => Lumen.Triage.PathPattern.Matches(inputPath, p)).Order(StringComparer.Ordinal));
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
    internal static void CollocatedLinks(RepositoryIndex index, List<Link> links)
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
}
