namespace Lumen.Code.TypeScript.Modules;

/// <summary>Reads a file's imports and exports from its tree. Only literal specifiers count: a built one names nothing.</summary>
internal static class ModuleReader
{
    internal const string Default = "default";
    private const string All = "*";

    public static ModuleFile Read(TypeScriptTree tree)
    {
        List<ModuleImport> imports = [];
        List<ModuleExport> exports = [];
        for (int i = 0; i < tree.Nodes.Count; i++)
        {
            // Statements inside "declare module 'x' { }" describe that module, not this file.
            bool atTop = tree.Nodes[i].Parent == 0;
            switch (tree.Nodes[i].Kind)
            {
                case "import_statement" when atTop:
                    ReadImport(tree, i, imports);
                    break;
                case "export_statement" when atTop:
                    ReadExport(tree, i, exports);
                    break;
                case "call_expression":
                    ReadCall(tree, i, imports);
                    break;
            }
        }

        return new ModuleFile(imports, exports);
    }

    private static void ReadImport(TypeScriptTree tree, int statement, List<ModuleImport> imports)
    {
        List<ImportedName> names = [];
        bool isTypeOnly = HasToken(tree, statement, "type");
        bool namesAreTypes = true;
        int? source = tree.Child(statement, "source");
        foreach (int clause in tree.Children(statement))
        {
            // import x = require('./x')
            if (tree.Nodes[clause].Kind == "import_require_clause")
            {
                source = tree.Child(clause, "source");
                names.AddRange(tree.Children(clause).Where(c => tree.Nodes[c].Kind == "identifier").Take(1).Select(c => new ImportedName(All, Text(tree, c))));
                namesAreTypes = false;
            }

            if (tree.Nodes[clause].Kind != "import_clause")
            {
                continue;
            }

            foreach (int part in tree.Children(clause))
            {
                switch (tree.Nodes[part].Kind)
                {
                    case "identifier":
                        names.Add(new ImportedName(Default, Text(tree, part)));
                        namesAreTypes = false;
                        break;
                    case "namespace_import":
                        names.AddRange(tree.Children(part).Where(c => tree.Nodes[c].Kind == "identifier").Select(c => new ImportedName(All, Text(tree, c))));
                        namesAreTypes = false;
                        break;
                    case "named_imports":
                        foreach (int specifier in Specifiers(tree, part, "import_specifier"))
                        {
                            string name = NameOf(tree, specifier, "name");
                            names.Add(new ImportedName(name, tree.Child(specifier, "alias") is { } alias ? Text(tree, alias) : name));
                            namesAreTypes &= HasToken(tree, specifier, "type");
                        }

                        break;
                }
            }
        }

        if (source is { } from && Literal(tree, from) is { } literal)
        {
            imports.Add(new ModuleImport(literal.Text, literal.Start, names, isTypeOnly || (names.Count > 0 && namesAreTypes)));
        }
    }

    /// <summary><c>import('./x')</c> and <c>require('./x')</c>, wherever they are.</summary>
    private static void ReadCall(TypeScriptTree tree, int call, List<ModuleImport> imports)
    {
        if (tree.Child(call, "function") is not { } function || tree.Child(call, "arguments") is not { } arguments
            || !(tree.Nodes[function].Kind == "import" || (tree.Nodes[function].Kind == "identifier" && tree.TextOf(function) is "require")))
        {
            return;
        }

        int first = tree.Children(arguments).FirstOrDefault(c => tree.Nodes[c].IsNamed && tree.Nodes[c].Kind != "comment");
        if (first > 0 && Literal(tree, first) is { } literal)
        {
            imports.Add(new ModuleImport(literal.Text, literal.Start, [], IsType(tree, call)));
        }
    }

    /// <summary>Whether <c>import('./x')</c> is written where a type goes: <c>let a: import('./x').T</c>, <c>typeof import('./x')</c>.</summary>
    private static bool IsType(TypeScriptTree tree, int call)
    {
        int node = call;
        while (tree.Nodes[tree.Nodes[node].Parent].Kind == "member_expression")
        {
            node = tree.Nodes[node].Parent;
        }

        int parent = tree.Nodes[node].Parent;
        string kind = tree.Nodes[parent].Kind;
        return kind.EndsWith("_type", StringComparison.Ordinal)
            || kind is "type_annotation" or "type_arguments" or "type_query" or "type_alias_declaration" or "constraint"
            || (kind is "as_expression" or "satisfies_expression" && tree.Children(parent).First() != node)
            || (kind == "unary_expression" && HasToken(tree, parent, "typeof"));
    }

    private static void ReadExport(TypeScriptTree tree, int statement, List<ModuleExport> exports)
    {
        int start = tree.Nodes[statement].Start;
        string? from = null;
        if (tree.Child(statement, "source") is { } source)
        {
            if (Literal(tree, source) is not { } literal)
            {
                return;
            }

            from = literal.Text;
        }

        // export default …: a declaration or an expression.
        if (HasToken(tree, statement, Default))
        {
            int? value = tree.Child(statement, "value") ?? tree.Child(statement, "declaration");
            string? named = value is not { } v ? null
                : tree.Nodes[v].Kind == "identifier" ? Text(tree, v)
                : tree.Child(statement, "declaration") is not null && tree.Child(v, "name") is { } name ? Text(tree, name)
                : null;
            exports.Add(new ModuleExport(Default, named, null, start));
            return;
        }

        if (tree.Child(statement, "declaration") is { } declaration)
        {
            exports.AddRange(DeclaredNames(tree, declaration).Select(n => new ModuleExport(Text(tree, n), Text(tree, n), null, tree.Nodes[n].Start)));
            return;
        }

        foreach (int part in tree.Children(statement))
        {
            switch (tree.Nodes[part].Kind)
            {
                case "*" when from is not null:
                    exports.Add(new ModuleExport(All, All, from, start));
                    break;
                case "namespace_export" when from is not null:
                    int name = tree.Children(part).LastOrDefault(c => tree.Nodes[c].IsNamed);
                    exports.Add(new ModuleExport(NameText(tree, name), All, from, tree.Nodes[name].Start));
                    break;
                case "export_clause":
                    foreach (int specifier in Specifiers(tree, part, "export_specifier"))
                    {
                        string inner = NameOf(tree, specifier, "name");
                        string outer = tree.Child(specifier, "alias") is null ? inner : NameOf(tree, specifier, "alias");
                        exports.Add(new ModuleExport(outer, inner, from, tree.Nodes[specifier].Start));
                    }

                    break;
            }
        }
    }

    /// <summary>The names a declaration gives, destructured ones included: <c>export const { a, b: c } = x</c> gives a and c.</summary>
    private static IEnumerable<int> DeclaredNames(TypeScriptTree tree, int declaration)
    {
        switch (tree.Nodes[declaration].Kind)
        {
            case "ambient_declaration":
                return tree.Children(declaration).Where(c => tree.Nodes[c].IsNamed).SelectMany(c => DeclaredNames(tree, c));
            case "lexical_declaration" or "variable_declaration":
                return tree.Children(declaration).Where(c => tree.Nodes[c].Kind == "variable_declarator")
                    .Select(c => tree.Child(c, "name")).OfType<int>().SelectMany(c => BoundNames(tree, c));
            default:
                return tree.Child(declaration, "name") is { } name ? [name] : [];
        }
    }

    internal static IEnumerable<int> BoundNames(TypeScriptTree tree, int pattern) => tree.Nodes[pattern].Kind switch
    {
        "identifier" or "shorthand_property_identifier_pattern" => [pattern],
        "pair_pattern" => tree.Child(pattern, "value") is { } value ? BoundNames(tree, value) : [],
        "assignment_pattern" or "object_assignment_pattern" => tree.Child(pattern, "left") is { } left ? BoundNames(tree, left) : [],
        "object_pattern" or "array_pattern" or "rest_pattern" => tree.Children(pattern).SelectMany(c => BoundNames(tree, c)),
        _ => [],
    };

    private static IEnumerable<int> Specifiers(TypeScriptTree tree, int list, string kind) =>
        tree.Children(list).Where(c => tree.Nodes[c].Kind == kind && tree.Child(c, "name") is not null);

    private static bool HasToken(TypeScriptTree tree, int node, string token) => tree.Children(node).Any(c => !tree.Nodes[c].IsNamed && tree.Nodes[c].Kind == token);

    private static string NameOf(TypeScriptTree tree, int specifier, string field) => NameText(tree, tree.Child(specifier, field)!.Value);

    /// <summary>A name, which may be written as a string: <c>export { x as 'a-b' }</c>.</summary>
    private static string NameText(TypeScriptTree tree, int node) => Literal(tree, node)?.Text ?? Text(tree, node);

    private static string Text(TypeScriptTree tree, int node) => tree.TextOf(node).ToString();

    /// <summary>A string's text, or null when the node isn't a plain string: no escapes, which no real specifier has.</summary>
    internal static (string Text, int Start)? Literal(TypeScriptTree tree, int node)
    {
        TypeScriptNode text = tree.Nodes[node];
        bool isPlain = text.Kind is "string" or "template_string" && text.End - text.Start >= 2
            && tree.Children(node).All(c => !tree.Nodes[c].IsNamed || tree.Nodes[c].Kind == "string_fragment");
        return isPlain ? (tree.Text[(text.Start + 1)..(text.End - 1)], text.Start + 1) : null;
    }
}
