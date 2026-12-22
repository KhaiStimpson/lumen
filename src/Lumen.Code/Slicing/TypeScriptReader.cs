using System.Text.RegularExpressions;
using Lumen.Code.TypeScript;
using Lumen.Code.TypeScript.Modules;

namespace Lumen.Code.Slicing;

/// <summary>
/// Reads a TypeScript tree for the slicer. Links are between declarations rather than files: one <c>api.ts</c> holds the
/// calls of every page, and a page is only about those it makes.
/// </summary>
internal static partial class TypeScriptReader
{
    /// <summary>Objects inside objects (<c>api.orders.list</c>) that are taken apart.</summary>
    private const int MaxMemberDepth = 3;

    /// <summary>Variables and wrappers looked through to find a URL's text.</summary>
    private const int MaxValueDepth = 6;

    private const int MaxArguments = 3;

    /// <summary>Pieces one URL is put together from.</summary>
    private const int MaxUrlParts = 100;

    /// <summary>The packages whose functions make requests.</summary>
    internal static readonly string[] ClientPackages = ["axios", "ky"];

    public static TypeScriptFile Read(string path, TypeScriptTree tree)
    {
        ModuleFile module = ModuleReader.Read(tree);
        Reading reading = new(tree, module);
        return new TypeScriptFile(path, module, reading.Declarations(), reading.Routes(), reading.ImportLines());
    }

    private sealed partial class Reading(TypeScriptTree tree, ModuleFile module)
    {
        private int[]? _lineStarts;
        private HashSet<string>? _imported;
        private int _partsLeft;
        private readonly HashSet<string> _declared = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Draft> _drafts = new(StringComparer.Ordinal);

        public Dictionary<string, int> ImportLines() =>
            module.Imports.GroupBy(i => i.Specifier, StringComparer.Ordinal).ToDictionary(g => g.Key, g => LineOf(g.First().Start), StringComparer.Ordinal);

        public List<ScriptDeclaration> Declarations()
        {
            List<(string Name, int Node, int Whole)> found = [];
            List<int> loose = [];
            foreach (int statement in tree.Children(0).Where(s => tree.Nodes[s].IsNamed))
            {
                Declared(statement, statement, found, loose);
            }

            _declared.UnionWith(found.Select(f => f.Name));
            foreach ((string name, int node, int whole) in found)
            {
                Take(name, node, whole, 0);
            }

            foreach (int statement in loose)
            {
                Get("", statement).Use(this, statement);
            }

            return [.. _drafts.Values.Select(d => d.Done())];
        }

        /// <summary>The names a top-level statement declares, each with the node that is its value or itself.</summary>
        private void Declared(int statement, int whole, List<(string Name, int Node, int Whole)> found, List<int> loose)
        {
            switch (tree.Nodes[statement].Kind)
            {
                case "import_statement" or "comment" or "hash_bang_line":
                    return;
                case "export_statement" when tree.Child(statement, "declaration") is { } declaration:
                    if (tree.Child(declaration, "name") is null && !IsVariables(declaration))
                    {
                        found.Add((ModuleReader.Default, declaration, whole));
                        return;
                    }

                    Declared(declaration, whole, found, loose);
                    return;
                case "export_statement" when tree.Child(statement, "value") is { } value:
                    if (tree.Nodes[value].Kind != "identifier")
                    {
                        found.Add((ModuleReader.Default, value, whole));
                    }

                    return;
                case "export_statement":
                    return;
                case "ambient_declaration":
                    foreach (int inner in tree.Children(statement).Where(c => tree.Nodes[c].IsNamed && (tree.Child(c, "name") is not null || IsVariables(c))))
                    {
                        Declared(inner, whole, found, loose);
                    }

                    return;
                case "lexical_declaration" or "variable_declaration":
                    foreach (int declarator in tree.Children(statement).Where(c => tree.Nodes[c].Kind == "variable_declarator"))
                    {
                        found.AddRange(ModuleReader.BoundNames(tree, tree.Child(declarator, "name") ?? declarator).Select(n => (Text(n), declarator, whole)));
                    }

                    return;
                default:
                    if (tree.Nodes[statement].Kind.EndsWith("_declaration", StringComparison.Ordinal) && tree.Child(statement, "name") is { } name)
                    {
                        found.Add((Text(name), statement, whole));
                        return;
                    }

                    loose.Add(statement);
                    return;
            }
        }

        private bool IsVariables(int node) => tree.Nodes[node].Kind is "lexical_declaration" or "variable_declaration";

        private Draft Get(string name, int whole)
        {
            if (!_drafts.TryGetValue(name, out Draft? draft))
            {
                _drafts[name] = draft = new Draft(name, LineOf(tree.Nodes[whole].Start), LineOf(tree.Nodes[whole].End));
            }

            return draft;
        }

        private void Take(string name, int node, int whole, int depth)
        {
            Draft draft = Get(name, whole);
            int value = tree.Nodes[node].Kind == "variable_declarator" && tree.Child(node, "value") is { } v ? Unwrapped(v) : node;
            switch (tree.Nodes[value].Kind)
            {
                case "object" when depth < MaxMemberDepth:
                    // A type written beside it, then each member on its own.
                    if (value != node && tree.Child(node, "type") is { } type)
                    {
                        draft.Use(this, type);
                    }

                    foreach (int entry in tree.Children(value).Where(c => tree.Nodes[c].IsNamed))
                    {
                        if (tree.Nodes[entry].Kind == "pair" && MemberName(tree.Child(entry, "key")) is { } key && tree.Child(entry, "value") is { } inner)
                        {
                            Member(draft, name, key, Unwrapped(inner), entry, depth);
                        }
                        else if (tree.Nodes[entry].Kind == "method_definition" && MemberName(tree.Child(entry, "name")) is { } method)
                        {
                            Member(draft, name, method, entry, entry, depth);
                        }
                        else
                        {
                            draft.Use(this, entry);
                        }
                    }

                    return;
                case "class_declaration" or "abstract_class_declaration" or "class" when depth < MaxMemberDepth && tree.Child(value, "body") is { } body:
                    foreach (int part in tree.Children(value).Where(c => c != body))
                    {
                        draft.Use(this, part);
                    }

                    foreach (int entry in tree.Children(body).Where(c => tree.Nodes[c].IsNamed))
                    {
                        if (tree.Nodes[entry].Kind is "method_definition" or "public_field_definition" or "field_definition"
                            && MemberName(tree.Child(entry, "name") ?? tree.Child(entry, "property")) is { } key && key != "constructor")
                        {
                            Member(draft, name, key, tree.Nodes[entry].Kind != "method_definition" && tree.Child(entry, "value") is { } field ? Unwrapped(field) : entry, entry, depth);
                        }
                        else
                        {
                            draft.Use(this, entry);
                        }
                    }

                    return;
                default:
                    draft.Value ??= value == node && tree.Nodes[node].Kind.EndsWith("_declaration", StringComparison.Ordinal) ? null : Url(value, null, 0);
                    draft.Describe(this, value);
                    draft.Use(this, node);
                    return;
            }
        }

        private void Member(Draft owner, string name, string key, int value, int entry, int depth)
        {
            string member = $"{name}.{key}";
            owner.Members.Add(member);
            Take(member, value, entry, depth + 1);
        }

        private string? MemberName(int? key) => key is not { } k ? null
            : tree.Nodes[k].Kind is "property_identifier" or "private_property_identifier" ? Text(k)
            : ModuleReader.Literal(tree, k)?.Text is { Length: > 0 } text && !text.Contains('.', StringComparison.Ordinal) ? text
            : null;

        /// <summary>Without <c>as const</c>, <c>satisfies T</c>, <c>!</c>, brackets and <c>Object.freeze()</c>.</summary>
        private int Unwrapped(int node)
        {
            for (int i = 0; i < MaxValueDepth; i++)
            {
                int? inner = tree.Nodes[node].Kind switch
                {
                    "as_expression" or "satisfies_expression" or "non_null_expression" or "parenthesized_expression" => Named(node).Cast<int?>().FirstOrDefault(),
                    "call_expression" when tree.Child(node, "function") is { } f && tree.TextOf(f) is "Object.freeze" && tree.Child(node, "arguments") is { } a => Named(a).Cast<int?>().FirstOrDefault(),
                    _ => null,
                };
                if (inner is not { } next)
                {
                    break;
                }

                node = next;
            }

            return node;
        }

        private IEnumerable<int> Named(int node) => tree.Children(node).Where(c => tree.Nodes[c].IsNamed && tree.Nodes[c].Kind != "comment");

        private string Text(int node) => tree.TextOf(node).ToString();

        private int LineOf(int position)
        {
            int at = Array.BinarySearch(_lineStarts ??= LineStarts(tree.Text), position);
            return at >= 0 ? at + 1 : ~at;
        }

        private static int[] LineStarts(string text)
        {
            List<int> starts = [0];
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n')
                {
                    starts.Add(i + 1);
                }
            }

            return [.. starts];
        }

        /// <summary>"orderApi.list" for <c>orderApi.list</c> and <c>orderApi?.list</c>; null when it starts with anything but a name.</summary>
        private string? Dotted(int node)
        {
            List<string> parts = [];
            while (tree.Nodes[node].Kind == "member_expression")
            {
                if (tree.Child(node, "property") is not { } property || tree.Child(node, "object") is not { } target || parts.Count > MaxMemberDepth + 1)
                {
                    return null;
                }

                parts.Add(Text(property));
                node = tree.Nodes[target].Kind == "non_null_expression" ? Unwrapped(target) : target;
            }

            if (tree.Nodes[node].Kind is not ("identifier" or "this"))
            {
                return null;
            }

            parts.Add(Text(node));
            parts.Reverse();
            return string.Join('.', parts);
        }

        /// <summary>A declaration being read. A name declared twice (overloads, a type beside a value) is one.</summary>
        private sealed class Draft(string name, int startLine, int endLine)
        {
            private readonly HashSet<string> _references = new(StringComparer.Ordinal);
            private readonly List<ScriptCall> _calls = [];
            private readonly HashSet<string> _loaded = new(StringComparer.Ordinal);
            private List<string> _parameters = [];
            private IReadOnlyList<UrlPart>? _clientBase;
            private string? _instanceOf;

            public List<string> Members { get; } = [];

            public IReadOnlyList<UrlPart>? Value { get; set; }

            public ScriptDeclaration Done() => new(name, startLine, endLine)
            {
                References = [.. _references],
                Calls = _calls,
                LoadedModules = [.. _loaded],
                Parameters = _parameters,
                Value = Value,
                ClientBase = _clientBase,
                InstanceOf = _instanceOf,
                Members = [.. Members.Distinct(StringComparer.Ordinal)],
            };

            /// <summary>What the value is, when it is a function, a client or an instance.</summary>
            public void Describe(Reading reading, int value)
            {
                TypeScriptTree tree = reading.Tree;
                if (tree.Child(value, "parameters") is { } parameters)
                {
                    _parameters = [.. reading.Named(parameters).Select(p => tree.Child(p, "pattern") is { } pattern && tree.Nodes[pattern].Kind == "identifier" ? reading.Text(pattern)
                        : tree.Nodes[p].Kind == "identifier" ? reading.Text(p)
                        : tree.Nodes[p].Kind == "assignment_pattern" && tree.Child(p, "left") is { } left && tree.Nodes[left].Kind == "identifier" ? reading.Text(left)
                        : "")];
                }
                else if (tree.Child(value, "parameter") is { } parameter)
                {
                    _parameters = [reading.Text(parameter)];
                }

                if (tree.Nodes[value].Kind == "call_expression" && tree.Child(value, "function") is { } function && reading.Dotted(function) is { } callee && callee.EndsWith(".create", StringComparison.Ordinal) && reading.IsClientPackage(callee.Split('.')[0]))
                {
                    int options = tree.Child(value, "arguments") is { } arguments ? reading.Named(arguments).FirstOrDefault() : 0;
                    _clientBase = options > 0 && tree.Nodes[options].Kind == "object" && (reading.Property(options, "baseURL") ?? reading.Property(options, "prefixUrl")) is { } start
                        ? reading.Url(start, null, 0) ?? [new UrlPart(UrlPartKind.Unknown)]
                        : [];
                }

                if (tree.Nodes[value].Kind == "new_expression" && tree.Child(value, "constructor") is { } type && tree.Nodes[type].Kind == "identifier")
                {
                    _instanceOf = reading.Text(type);
                }
            }

            /// <summary>Adds what is under a node: the names it uses, its calls and the modules it loads.</summary>
            public void Use(Reading reading, int root)
            {
                TypeScriptTree tree = reading.Tree;
                Dictionary<string, int> locals = reading.Locals(root, out HashSet<string> hidden);
                for (int i = root; i < Math.Max(root + 1, tree.Nodes[root].After); i++)
                {
                    switch (tree.Nodes[i].Kind)
                    {
                        case "identifier" or "type_identifier" or "shorthand_property_identifier":
                            string text = reading.Text(i);
                            if (reading.IsKnown(text) && text != name && !hidden.Contains(text))
                            {
                                _references.Add(reading.WithMembers(i, text));
                            }

                            break;
                        case "this" when name.Contains('.', StringComparison.Ordinal):
                            // this.request() in a method of OrderApi is OrderApi.request.
                            string own = name[..name.LastIndexOf('.')];
                            if (reading.WithMembers(i, own) is var member && member != own)
                            {
                                _references.Add(member);
                            }

                            break;
                        case "call_expression":
                            Call(reading, i, locals);
                            break;
                    }
                }
            }

            private void Call(Reading reading, int call, Dictionary<string, int> locals)
            {
                TypeScriptTree tree = reading.Tree;
                if (tree.Child(call, "function") is not { } function || tree.Child(call, "arguments") is not { } list || tree.Nodes[list].Kind != "arguments")
                {
                    return;
                }

                // The grammar reads await api.get<Order>('/x') as (await api.get)<Order>('/x').
                if (tree.Nodes[function].Kind == "await_expression" && reading.Named(function).ToArray() is [int awaited, ..])
                {
                    function = awaited;
                }

                int[] arguments = [.. reading.Named(list).Take(MaxArguments)];
                if (tree.Nodes[function].Kind == "import")
                {
                    if (arguments.Length > 0 && ModuleReader.Literal(tree, arguments[0]) is { } specifier)
                    {
                        _loaded.Add(specifier.Text);
                    }

                    return;
                }

                if (reading.Dotted(function) is not { } callee)
                {
                    return;
                }

                ScriptArgument[] read = [.. arguments.Select(a => new ScriptArgument(
                    tree.Nodes[a].Kind == "object" ? reading.Property(a, "url") is { } url ? reading.Url(url, locals, 0) : null : reading.Url(a, locals, 0),
                    reading.Method(a, locals, 0)))];

                // Any call of this repository's own code may wrap a request; of others' only those given a path are.
                if (callee.StartsWith("this.", StringComparison.Ordinal) || reading.IsKnown(callee.Split('.')[0])
                    || read.Any(a => a.Url is { } parts && parts.Any(p => p.Kind == UrlPartKind.Name || (p.Kind == UrlPartKind.Literal && p.Text.Contains('/', StringComparison.Ordinal)))))
                {
                    if (callee.StartsWith("this.", StringComparison.Ordinal) && name.Contains('.', StringComparison.Ordinal))
                    {
                        callee = name[..name.LastIndexOf('.')] + callee["this".Length..];
                    }

                    _calls.Add(new ScriptCall(callee, read, reading.LineOf(tree.Nodes[call].Start), tree.Nodes[call].End));
                }
            }
        }

        private TypeScriptTree Tree => tree;

        private bool IsClientPackage(string name) => module.Imports.Any(i => ClientPackages.Contains(i.Specifier) && i.Names.Any(n => n.Local == name));

        private bool IsKnown(string name) =>
            (_imported ??= module.Imports.SelectMany(i => i.Names).Select(n => n.Local).ToHashSet(StringComparer.Ordinal)).Contains(name) || _declared.Contains(name);

        /// <summary>"orderApi" with the members read from it: "orderApi.list".</summary>
        private string WithMembers(int node, string name)
        {
            for (int i = 0; i <= MaxMemberDepth; i++)
            {
                int parent = tree.Nodes[node].Parent;
                if (tree.Nodes[parent].Kind is not "member_expression" || tree.Child(parent, "object") != node || tree.Child(parent, "property") is not { } property)
                {
                    break;
                }

                name = $"{name}.{Text(property)}";
                node = parent;
            }

            return name;
        }

        /// <summary>Variables declared once inside a declaration, with their values; and every name it declares, which hides an outer one.</summary>
        private Dictionary<string, int> Locals(int root, out HashSet<string> hidden)
        {
            Dictionary<string, int> values = new(StringComparer.Ordinal);
            hidden = new HashSet<string>(StringComparer.Ordinal);
            for (int i = root + 1; i < tree.Nodes[root].After; i++)
            {
                int? pattern = tree.Nodes[i].Kind switch
                {
                    "variable_declarator" => tree.Child(i, "name"),
                    "required_parameter" or "optional_parameter" => tree.Child(i, "pattern"),
                    "arrow_function" => tree.Child(i, "parameter"),
                    _ => null,
                };
                if (pattern is not { } names)
                {
                    continue;
                }

                foreach (string bound in ModuleReader.BoundNames(tree, names).Select(Text))
                {
                    if (!hidden.Add(bound))
                    {
                        values.Remove(bound);
                    }
                    else if (tree.Nodes[i].Kind == "variable_declarator" && tree.Nodes[names].Kind == "identifier" && tree.Child(i, "value") is { } value)
                    {
                        values[bound] = value;
                    }
                }
            }

            return values;
        }

        private int? Property(int node, string name) => tree.Children(node)
            .Where(c => tree.Nodes[c].Kind == "pair" && MemberName(tree.Child(c, "key")) == name).Select(c => tree.Child(c, "value")).FirstOrDefault(v => v is not null);

        // URLs

        /// <summary>An expression as the text it makes, or null when it isn't text at all (an object, a function).</summary>
        private List<UrlPart>? Url(int node, Dictionary<string, int>? locals, int depth)
        {
            // In all, not only in depth: a text of twenty variables that each hold twenty more grows without end.
            _partsLeft = depth == 0 ? MaxUrlParts : _partsLeft - 1;
            node = Unwrapped(node);
            if (depth > MaxValueDepth || _partsLeft <= 0)
            {
                return [new UrlPart(UrlPartKind.Unknown)];
            }

            switch (tree.Nodes[node].Kind)
            {
                case "string":
                    return [new UrlPart(UrlPartKind.Literal, tree.Text[(tree.Nodes[node].Start + 1)..Math.Max(tree.Nodes[node].Start + 1, tree.Nodes[node].End - 1)])];
                case "template_string":
                    return [.. Named(node).SelectMany(c => tree.Nodes[c].Kind == "template_substitution"
                        ? Named(c).Take(1).SelectMany(inner => Url(inner, locals, depth + 1) ?? [new UrlPart(UrlPartKind.Unknown)])
                        : [new UrlPart(UrlPartKind.Literal, Text(c))])];
                case "binary_expression" when tree.Child(node, "left") is { } left && tree.Child(node, "right") is { } right && tree.Child(node, "operator") is { } sign:
                    return tree.TextOf(sign) switch
                    {
                        "+" => [.. Url(left, locals, depth + 1) ?? [new UrlPart(UrlPartKind.Unknown)], .. Url(right, locals, depth + 1) ?? [new UrlPart(UrlPartKind.Unknown)]],

                        // import.meta.env.VITE_API_URL ?? 'http://localhost:5000/api': the default says what the paths look like.
                        "||" or "??" when Url(right, locals, depth + 1) is [{ Kind: UrlPartKind.Literal }, ..] fallback => fallback,
                        _ => [Hole(node)],
                    };
                case "identifier" when locals is not null && locals.TryGetValue(Text(node), out int value):
                    return Url(value, locals, depth + 1);
                case "identifier":
                    return [new UrlPart(UrlPartKind.Name, Text(node))];
                case "member_expression":
                    return [IsQuery(node) || Dotted(node) is not { } dotted ? Hole(node) : new UrlPart(UrlPartKind.Name, dotted)];
                case "new_expression" when tree.Child(node, "constructor") is { } type && tree.TextOf(type) is "URL" && tree.Child(node, "arguments") is { } arguments && Named(arguments).ToArray() is [int first, ..]:
                    return Url(first, locals, depth + 1);
                case "object" or "array" or "arrow_function" or "function_expression" or "class" or "number" or "true" or "false" or "null" or "regex":
                    return null;
                default:
                    return [Hole(node)];
            }
        }

        private UrlPart Hole(int node) => new(IsQuery(node) ? UrlPartKind.Query : UrlPartKind.Unknown);

        /// <summary><c>${id ? `?id=${id}` : ''}</c>, <c>params.toString()</c>, <c>buildQueryString(filter)</c>: written, or named, as a query string.</summary>
        private bool IsQuery(int node) => tree.Nodes[node].End - tree.Nodes[node].Start < 500 && QueryText().IsMatch(Text(node));

        [GeneratedRegex("""['"`]\?|(^|[.\W])(\w*query|\w*params|queryString|qs|search)(\.toString\(\))?$|^[\w.]*(query|params)\w*\(""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex QueryText();

        private MethodSource Method(int node, Dictionary<string, int> locals, int depth)
        {
            node = Unwrapped(node);
            if (tree.Nodes[node].Kind == "identifier")
            {
                return locals.TryGetValue(Text(node), out int value) && depth < MaxValueDepth ? Method(value, locals, depth + 1) : new MethodSource(MethodSourceKind.Options, Text(node));
            }

            if (tree.Nodes[node].Kind != "object")
            {
                return MethodSource.Unknown;
            }

            if (Property(node, "method") is { } method)
            {
                method = Unwrapped(method);
                return ModuleReader.Literal(tree, method) is { } literal ? new MethodSource(MethodSourceKind.Literal, literal.Text.ToUpperInvariant())
                    : Dotted(method) is { } name ? new MethodSource(MethodSourceKind.Name, name)
                    : MethodSource.Unknown;
            }

            foreach (int entry in Named(node))
            {
                if (tree.Nodes[entry].Kind == "shorthand_property_identifier" && tree.TextOf(entry) is "method")
                {
                    return new MethodSource(MethodSourceKind.Name, "method");
                }

                if (tree.Nodes[entry].Kind == "spread_element")
                {
                    return Named(entry).FirstOrDefault() is > 0 and int spread && tree.Nodes[spread].Kind == "identifier" ? new MethodSource(MethodSourceKind.Options, Text(spread)) : MethodSource.Unknown;
                }
            }

            return MethodSource.Get;
        }
    }
}
