using Lumen.Code.Symbols;
using static Lumen.Code.Slicing.Links.StyleEdges;

namespace Lumen.Code.TypeScript.Modules;

/// <summary>
/// Reads <c>resolve.alias</c> from a Vite config without running it. Understood are literal paths and the usual ways to
/// write one next to the config (<c>path.resolve(__dirname, 'src')</c>, <c>fileURLToPath(new URL('./src', import.meta.url))</c>);
/// an alias written any other way is left out.
/// </summary>
internal static class ViteConfigReader
{
    public static IReadOnlyList<PathAlias> Read(string path, string text, CancellationToken cancellationToken)
    {
        // A config in plain JavaScript reads the same as one with JSX, which is what the parse gate takes.
        string extension = Path.GetExtension(path);
        string readAs = extension is ".js" or ".mjs" or ".cjs" ? Path.ChangeExtension(path, ".jsx") : path;
        if (TypeScriptSource.Parse(readAs, text, cancellationToken) is not { } tree)
        {
            return [];
        }

        string folder = RepoPath.DirectoryOf(path);
        for (int i = 0; i < tree.Nodes.Count; i++)
        {
            if (Value(tree, i, "resolve") is { } resolve && tree.Nodes[resolve].Kind == "object")
            {
                return tree.Children(resolve).Select(c => Value(tree, c, "alias")).OfType<int>().Take(1).SelectMany(a => Aliases(tree, a, folder)).ToList();
            }
        }

        return [];
    }

    private static IEnumerable<PathAlias> Aliases(TypeScriptTree tree, int alias, string folder)
    {
        foreach (int entry in tree.Children(alias))
        {
            // { '@': … } or [{ find: '@', replacement: … }]
            (string? find, int? replacement) = tree.Nodes[entry].Kind switch
            {
                "pair" => (Key(tree, entry), tree.Child(entry, "value")),
                "object" => (Property(tree, entry, "find") is { } f ? ModuleReader.Literal(tree, f)?.Text : null, Property(tree, entry, "replacement")),
                _ => (null, null),
            };
            if (!string.IsNullOrEmpty(find) && replacement is { } value && PathOf(tree, value, folder) is { } target)
            {
                // The name alone, and the name as a folder.
                string prefix = find.EndsWith('/') ? find : find + "/";
                yield return new PathAlias(find, null, [target]);
                yield return new PathAlias(prefix, "", [target.Length == 0 ? "*" : target + "/*"]);
            }
        }
    }

    /// <summary>The repository path an expression makes, or null when it isn't one of the ways understood.</summary>
    private static string? PathOf(TypeScriptTree tree, int node, string folder)
    {
        switch (tree.Nodes[node].Kind)
        {
            case "string" or "template_string" when ModuleReader.Literal(tree, node) is { } literal:
                // Vite takes "/src" from its root, which is the config's folder. "./src" would depend on the importing file.
                return literal.Text.StartsWith('/') ? Join(folder, literal.Text) : null;
            case "template_string":
                // `${__dirname}/src`
                int[] parts = [.. tree.Children(node).Where(c => tree.Nodes[c].IsNamed)];
                return parts is [int hole, int rest] && tree.Nodes[hole].Kind == "template_substitution" && tree.Nodes[rest].Kind == "string_fragment"
                    && tree.Children(hole).Where(c => tree.Nodes[c].IsNamed).Take(2).ToArray() is [int inner] && IsConfigFolder(tree, inner)
                    ? Join(folder, tree.TextOf(rest).ToString())
                    : null;
            case "member_expression" when tree.Child(node, "object") is { } url && tree.Child(node, "property") is { } property && tree.TextOf(property) is "pathname":
                return UrlPath(tree, url, folder);
            case "call_expression" when tree.Child(node, "function") is { } function && tree.Child(node, "arguments") is { } list:
                int[] arguments = Named(tree, list);
                return tree.TextOf(function) switch
                {
                    "fileURLToPath" or "url.fileURLToPath" when arguments is [int url] => UrlPath(tree, url, folder),
                    "path.resolve" or "resolve" or "path.join" or "join" => Joined(tree, arguments, folder),
                    _ => null,
                };
            default:
                return IsConfigFolder(tree, node) ? folder : null;
        }
    }

    private static string? Joined(TypeScriptTree tree, int[] arguments, string folder)
    {
        if (arguments.Length == 0)
        {
            return null;
        }

        // resolve('src') is taken from where Vite is started, which is the config's folder.
        string? path = IsConfigFolder(tree, arguments[0]) ? folder : Relative(arguments[0], folder);
        foreach (int argument in arguments.Skip(1))
        {
            path = path is null ? null : Relative(argument, path);
        }

        return path;

        string? Relative(int argument, string from) =>
            ModuleReader.Literal(tree, argument) is { } literal && !literal.Text.StartsWith('/') ? Join(from, literal.Text) : null;
    }

    /// <summary><c>new URL('./src', import.meta.url)</c></summary>
    private static string? UrlPath(TypeScriptTree tree, int node, string folder) =>
        tree.Nodes[node].Kind == "new_expression" && tree.Child(node, "constructor") is { } type && tree.TextOf(type) is "URL"
        && tree.Child(node, "arguments") is { } list && Named(tree, list) is [int path, int origin] && tree.TextOf(origin) is "import.meta.url"
        && ModuleReader.Literal(tree, path) is { } literal && !literal.Text.StartsWith('/') && !literal.Text.Contains(':', StringComparison.Ordinal)
            ? Join(folder, literal.Text)
            : null;

    private static bool IsConfigFolder(TypeScriptTree tree, int node) => tree.TextOf(node) is "__dirname" or "import.meta.dirname" or "process.cwd()";

    private static int[] Named(TypeScriptTree tree, int list) => [.. tree.Children(list).Where(c => tree.Nodes[c].IsNamed && tree.Nodes[c].Kind != "comment")];

    private static int? Property(TypeScriptTree tree, int entry, string name) =>
        tree.Children(entry).Select(c => Value(tree, c, name)).FirstOrDefault(v => v is not null);

    /// <summary>The value of a <c>name: value</c> pair with this name, or null.</summary>
    private static int? Value(TypeScriptTree tree, int node, string name) =>
        tree.Nodes[node].Kind == "pair" && Key(tree, node) == name ? tree.Child(node, "value") : null;

    private static string? Key(TypeScriptTree tree, int pair) =>
        tree.Child(pair, "key") is not { } key ? null
        : tree.Nodes[key].Kind == "property_identifier" ? tree.TextOf(key).ToString()
        : ModuleReader.Literal(tree, key)?.Text;
}
