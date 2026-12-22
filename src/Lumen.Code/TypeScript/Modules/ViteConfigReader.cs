using Lumen.Code.Symbols;
using static Lumen.Code.Slicing.Links.StyleEdges;

namespace Lumen.Code.TypeScript.Modules;

/// <summary>
/// Reads <c>resolve.alias</c> from a Vite config without running it. Understood are literal paths and the usual ways to
/// write one next to the config (<c>path.resolve(__dirname, 'src')</c>, <c>fileURLToPath(new URL('./src', import.meta.url))</c>);
/// an alias written any other way is left out. So is all of a config that has syntax errors or could be one of several.
/// </summary>
internal static class ViteConfigReader
{
    /// <summary>Wrappers around the config object that are looked through; real ones have two or three.</summary>
    private const int MaxDepth = 10;

    public static IReadOnlyList<PathAlias> Read(string path, string text, CancellationToken cancellationToken)
    {
        // A config in plain JavaScript reads the same as one with JSX, which is what the parse gate takes.
        string extension = Path.GetExtension(path);
        string readAs = extension is ".js" or ".mjs" or ".cjs" ? Path.ChangeExtension(path, ".jsx") : path;
        if (TypeScriptSource.Parse(readAs, text, cancellationToken) is not { HasErrors: false } tree)
        {
            return [];
        }

        string folder = RepoPath.DirectoryOf(path);
        if (Exported(tree) is not { } exported)
        {
            return [];
        }

        // Two that set it, as one for each mode does, leave open which one holds.
        int[] resolves = [.. Configs(tree, exported, 0).Select(c => Property(tree, c, "resolve")).OfType<int>().Take(2)];
        return resolves is [int resolve] && Property(tree, resolve, "alias") is { } alias ? [.. Aliases(tree, alias, folder)] : [];
    }

    /// <summary>What the file exports as its default: <c>export default x</c> or <c>module.exports = x</c>.</summary>
    private static int? Exported(TypeScriptTree tree)
    {
        foreach (int statement in tree.Children(0))
        {
            if (tree.Nodes[statement].Kind == "export_statement" && tree.Child(statement, "value") is { } value)
            {
                return value;
            }

            if (tree.Nodes[statement].Kind == "expression_statement" && Named(tree, statement) is [int assignment, ..] && tree.Nodes[assignment].Kind == "assignment_expression"
                && tree.Child(assignment, "left") is { } left && tree.TextOf(left) is "module.exports")
            {
                return tree.Child(assignment, "right");
            }
        }

        return null;
    }

    /// <summary>The object literals an exported expression may come to.</summary>
    private static IEnumerable<int> Configs(TypeScriptTree tree, int node, int depth)
    {
        if (depth > MaxDepth)
        {
            return [];
        }

        switch (tree.Nodes[node].Kind)
        {
            case "object":
                return [node];
            case "parenthesized_expression" or "as_expression" or "satisfies_expression" or "await_expression":
                return Named(tree, node).Take(1).SelectMany(n => Configs(tree, n, depth + 1));
            case "call_expression" when tree.Child(node, "function") is { } function && tree.TextOf(function) is "defineConfig" or "mergeConfig" && tree.Child(node, "arguments") is { } arguments:
                return Named(tree, arguments).SelectMany(a => Configs(tree, a, depth + 1));
            case "arrow_function" or "function_expression" when tree.Child(node, "body") is { } body:
                return tree.Nodes[body].Kind == "statement_block"
                    ? Returned(tree, body).SelectMany(r => Named(tree, r).Take(1)).SelectMany(r => Configs(tree, r, depth + 1))
                    : Configs(tree, body, depth + 1);
            case "identifier":
                string name = tree.TextOf(node).ToString();
                int[] values = [.. tree.Children(0).Where(s => tree.Nodes[s].Kind is "lexical_declaration" or "variable_declaration").SelectMany(tree.Children)
                    .Where(d => tree.Nodes[d].Kind == "variable_declarator" && tree.Child(d, "name") is { } n && tree.TextOf(n).SequenceEqual(name))
                    .Select(d => tree.Child(d, "value")).OfType<int>().Take(1)];
                return values.SelectMany(v => Configs(tree, v, depth + 1));
            default:
                return [];
        }
    }

    /// <summary>The return statements of a function, without those of functions inside it.</summary>
    private static IEnumerable<int> Returned(TypeScriptTree tree, int node) => tree.Children(node).SelectMany(c =>
        tree.Nodes[c].Kind == "return_statement" ? [c]
        : tree.Nodes[c].Kind.EndsWith("_statement", StringComparison.Ordinal) || tree.Nodes[c].Kind is "statement_block" or "else_clause" ? Returned(tree, c)
        : []);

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
