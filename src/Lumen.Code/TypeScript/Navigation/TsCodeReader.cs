using System.Text.RegularExpressions;
using Lumen.Code.Symbols;
using Lumen.Code.TypeScript.Modules;

namespace Lumen.Code.TypeScript.Navigation;

/// <summary>
/// Reads a tree's declarations and the names that use them, by the language's own scopes. Types are not worked out: a
/// member is only known when its owner's type is written down.
/// </summary>
internal static partial class TsCodeReader
{
    private const int MaxDetail = 300;

    public static TsCodeFile Read(string path, TypeScriptTree tree)
    {
        TsCodeFile file = new(path, tree.Text, ModuleReader.Read(tree));
        Reading reading = new(tree, file);
        reading.Declare();
        reading.Use();
        return file;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private sealed class Scope(Scope? parent, bool isFunction)
    {
        public Scope? Parent { get; } = parent;

        /// <summary>Where <c>var</c> declares.</summary>
        public bool IsFunction { get; } = isFunction;

        public Dictionary<string, TsSymbol>? Values { get; set; }

        public Dictionary<string, TsSymbol>? Types { get; set; }
    }

    private sealed partial class Reading(TypeScriptTree tree, TsCodeFile file)
    {
        /// <summary>The scope of what is inside each node.</summary>
        private readonly Scope[] _inside = new Scope[tree.Nodes.Count];

        /// <summary>What <c>this</c> is inside each node, when that is known.</summary>
        private readonly TsSymbol?[] _this = new TsSymbol?[tree.Nodes.Count];

        /// <summary>Where <c>this</c> is the class, not one of it.</summary>
        private readonly bool[] _isStatic = new bool[tree.Nodes.Count];

        /// <summary>Names that declare, so don't use.</summary>
        private readonly bool[] _taken = new bool[tree.Nodes.Count];

        /// <summary>Whose members the entries of a body, an object type or an object are.</summary>
        private readonly Dictionary<int, TsSymbol> _owners = [];

        /// <summary>The type an object literal is written for: its keys are that type's members.</summary>
        private readonly Dictionary<int, TsShape> _written = [];

        /// <summary>A component's props, by the function that is given them.</summary>
        private readonly Dictionary<int, TsShape> _props = [];

        private readonly List<TsName> _names = [];

        /// <summary>First pass: every declaration, so a use may come before it.</summary>
        public void Declare()
        {
            if (tree.Nodes.Count == 0)
            {
                return;
            }

            Scope top = new(null, isFunction: true) { Values = file.Values, Types = file.Types };
            _inside[0] = top;
            for (int i = 1; i < tree.Nodes.Count; i++)
            {
                TypeScriptNode node = tree.Nodes[i];
                Scope outer = ScopeOf(i);
                _this[i] = _this[node.Parent];
                _isStatic[i] = node.Kind == "class_static_block" || (tree.Nodes[node.Parent].Kind == "class_body" ? IsStatic(i) : _isStatic[node.Parent]);
                _inside[i] = !node.IsNamed ? outer : node.Kind switch
                {
                    "function_declaration" or "generator_function_declaration" or "function_expression" or "generator_function" or "function_signature" or "arrow_function"
                        or "method_definition" or "method_signature" or "abstract_method_signature" or "call_signature" or "construct_signature" or "function_type" or "constructor_type"
                        or "class_static_block" or "internal_module" or "module" => new Scope(outer, isFunction: true),

                    // A default value can't see what the body declares.
                    "statement_block" => new Scope(outer, isFunction: node.Field == "body" && _inside[node.Parent] != _inside[tree.Nodes[node.Parent].Parent] && _inside[node.Parent].IsFunction),
                    "class_declaration" or "abstract_class_declaration" or "class" or "interface_declaration" or "type_alias_declaration" or "for_statement"
                        or "for_in_statement" or "catch_clause" or "switch_body" or "enum_body" or "index_signature" or "conditional_type" => new Scope(outer, isFunction: false),
                    _ => outer,
                };
                if (node.IsNamed)
                {
                    Declare(i, node, outer);
                }
            }
        }

        /// <summary>The scope a node is in. What a conditional type infers is only known where the condition holds.</summary>
        private Scope ScopeOf(int i)
        {
            TypeScriptNode node = tree.Nodes[i];
            Scope scope = _inside[node.Parent];
            return tree.Nodes[node.Parent].Kind == "conditional_type" && node.Field != "consequence" ? scope.Parent! : scope;
        }

        private bool IsStatic(int member) => tree.Children(member).Any(c => tree.Nodes[c].Kind == "static");

        /// <summary>Where a <c>var</c> declares: its function's body, or its parameters when it repeats one.</summary>
        private static Scope Hoisted(Scope scope)
        {
            while (!scope.IsFunction && scope.Parent is { } parent)
            {
                scope = parent;
            }

            return scope;
        }

        /// <summary>The condition that an <c>infer</c> is in.</summary>
        private Scope? Condition(int infer)
        {
            for (int node = infer; tree.Nodes[node].Parent is >= 0 and var parent && node > 0; node = parent)
            {
                if (tree.Nodes[parent].Kind == "conditional_type" && tree.Nodes[node].Field == "right")
                {
                    return _inside[parent];
                }
            }

            return null;
        }

        private void Declare(int i, TypeScriptNode node, Scope outer)
        {
            switch (node.Kind)
            {
                case "function_declaration" or "generator_function_declaration" or "function_signature":
                    _this[i] = null;
                    if (Declared(i, i, outer, "function", CodeSymbolKind.Method, value: true, type: false) is { } function)
                    {
                        Callable(function, i);
                    }

                    break;
                case "function_expression" or "generator_function":
                    _this[i] = null;
                    if (tree.Child(i, "name") is not null)
                    {
                        Declared(i, i, _inside[i], "function", CodeSymbolKind.LocalFunction, value: true, type: false);
                    }

                    break;
                case "class_declaration" or "abstract_class_declaration" or "class":
                    Class(i, Declared(i, i, node.Kind == "class" ? _inside[i] : outer, "class", CodeSymbolKind.Class, value: true, type: true) ?? Unnamed(i, CodeSymbolKind.Class));
                    break;
                case "interface_declaration":
                    if (Declared(i, i, outer, "interface", CodeSymbolKind.Interface, value: false, type: true) is { } contract)
                    {
                        Owns(i, "body", contract);
                        contract.Shape = Join(contract.Shape, Named(i).Where(c => tree.Nodes[c].Kind is "extends_type_clause" or "extends_clause").SelectMany(Named).Select(t => ShapeOf(t)));
                    }

                    break;
                case "type_alias_declaration":
                    if (Declared(i, i, outer, "type", CodeSymbolKind.TypeAlias, value: false, type: true) is { } alias && tree.Child(i, "value") is { } type)
                    {
                        alias.Shape = ShapeOf(type, alias);
                    }

                    break;
                case "enum_declaration":
                    if (Declared(i, i, outer, "enum", CodeSymbolKind.Enum, value: true, type: true) is { } choices)
                    {
                        Owns(i, "body", choices);
                    }

                    break;
                case "internal_module":
                    if (tree.Child(i, "name") is { } name && tree.Nodes[name].Kind == "identifier" && Declared(i, i, outer, "namespace", CodeSymbolKind.Namespace, value: true, type: true) is { } space)
                    {
                        Owns(i, "body", space);
                    }

                    break;
                case "variable_declarator":
                    Variable(i, node, outer);
                    break;
                case "for_in_statement" when tree.Child(i, "kind") is { } kind && tree.Child(i, "left") is { } left:
                    string word = tree.TextOf(kind).ToString();
                    Bind(left, i, word == "var" ? Hoisted(outer) : _inside[i], word, CodeSymbolKind.Local, null);
                    break;
                case "required_parameter" or "optional_parameter" when tree.Child(i, "pattern") is { } pattern:
                    Parameter(i, pattern, outer);
                    break;
                case "formal_parameters":
                    // JavaScript's grammar has the names themselves here.
                    foreach (int plain in Named(i).Where(c => tree.Nodes[c].Kind is not ("required_parameter" or "optional_parameter" or "decorator")))
                    {
                        Bind(plain, plain, outer, "parameter", CodeSymbolKind.Parameter, _props.GetValueOrDefault(node.Parent));
                    }

                    break;
                case "arrow_function":
                    if (tree.Child(i, "parameter") is { } only)
                    {
                        Bind(only, only, _inside[i], "parameter", CodeSymbolKind.Parameter, null);
                    }

                    break;
                case "catch_clause" when tree.Child(i, "parameter") is { } caught:
                    Bind(caught, caught, _inside[i], "let", CodeSymbolKind.Local, null);
                    break;
                case "type_parameter" or "mapped_type_clause":
                    Declared(i, i, outer, "type parameter", CodeSymbolKind.TypeParameter, value: false, type: true);
                    break;
                case "infer_type" when Named(i).Cast<int?>().FirstOrDefault(c => tree.Nodes[c!.Value].Kind == "type_identifier") is { } inferred:
                    Add(inferred, i, Condition(i) ?? outer, "type parameter", CodeSymbolKind.TypeParameter, value: false, type: true);
                    break;
                case "index_signature" when tree.Child(i, "name") is { } key:
                    Add(key, i, _inside[i], "parameter", CodeSymbolKind.Parameter, value: true, type: false);
                    break;
                case "import_statement":
                    Import(i, outer);
                    break;
                case "import_alias" when Named(i).Cast<int?>().FirstOrDefault() is { } shortName && tree.Nodes[shortName].Kind == "identifier":
                    Add(shortName, i, outer, "import", CodeSymbolKind.Unknown, value: true, type: true);
                    break;
                case "export_statement":
                    Export(i, outer);
                    break;
                case "call_expression" or "new_expression":
                    CallSite(i, node);
                    break;
                case "method_definition" or "method_signature" or "abstract_method_signature" or "public_field_definition" or "field_definition" or "property_signature" or "pair" or "enum_assignment":
                    Member(i, node);
                    break;
                case "shorthand_property_identifier" or "property_identifier" when tree.Nodes[node.Parent].Kind is "object" or "enum_body":
                    Member(i, node);
                    break;
            }
        }

        private void Class(int i, TsSymbol symbol)
        {
            // const Client = class { … } is the constant's class.
            Owns(i, "body", symbol);
            symbol = tree.Child(i, "body") is { } body ? _owners[body] : symbol;
            symbol.IsClass = true;
            _this[i] = symbol;
            foreach (int heritage in Named(i).Where(c => tree.Nodes[c].Kind == "class_heritage"))
            {
                // JavaScript's grammar has the class itself here; TypeScript's has clauses.
                IEnumerable<int> clauses = Named(heritage).Where(c => tree.Nodes[c].Kind is "extends_clause" or "implements_clause");
                symbol.Shape = Join(symbol.Shape, clauses.Any() ? clauses.Where(c => tree.Nodes[c].Kind == "extends_clause").SelectMany(c => Named(c).Take(1)).Select(ValueShape) : Named(heritage).Take(1).Select(ValueShape));
            }
        }

        /// <summary>The type an expression itself is given by an <c>as</c>.</summary>
        private int? CastOf(int node)
        {
            int parent = tree.Nodes[node].Parent;
            while (tree.Nodes[parent].Kind == "parenthesized_expression")
            {
                parent = tree.Nodes[parent].Parent;
            }

            return tree.Nodes[parent].Kind == "as_expression" ? Cast(parent) : null;
        }

        /// <summary>The type in <c>x as Order</c>; null for <c>as const</c>, which says nothing of the kind.</summary>
        private int? Cast(int node)
        {
            while (tree.Nodes[node].Kind is "as_expression" or "satisfies_expression" or "non_null_expression" or "parenthesized_expression")
            {
                int[] parts = [.. Named(node)];
                if (parts.Length == 0)
                {
                    return null;
                }

                if (tree.Nodes[node].Kind == "as_expression" && parts.Length == 2)
                {
                    return parts[1];
                }

                node = parts[0];
            }

            return null;
        }

        private void Variable(int i, TypeScriptNode node, Scope outer)
        {
            if (tree.Child(i, "name") is not { } name)
            {
                return;
            }

            string word = tree.Nodes[node.Parent].Kind == "variable_declaration" ? "var" : tree.Child(node.Parent, "kind") is { } kind ? tree.TextOf(kind).ToString() : "const";
            Scope scope = word == "var" ? Hoisted(outer) : outer;
            int? given = tree.Child(i, "value");
            int? value = given is { } v ? Unwrapped(v) : null;
            int? type = tree.Child(i, "type") ?? (given is { } g ? Cast(g) : null);
            TsShape? shape = type is { } t ? ShapeOf(t) : null;
            string made = value is { } m ? tree.Nodes[m].Kind : "";
            bool isFunction = made is "arrow_function" or "function_expression" or "generator_function";
            if (tree.Nodes[name].Kind != "identifier")
            {
                Bind(name, i, scope, word, CodeSymbolKind.Local, shape ?? (value is { } from && type is null ? ValueShape(from) : null));
                return;
            }

            bool isTop = scope.Parent is null;
            TsSymbol? symbol = Add(name, i, scope, isFunction ? "function" : word, isFunction ? isTop ? CodeSymbolKind.Method : CodeSymbolKind.LocalFunction : isTop ? CodeSymbolKind.Constant : CodeSymbolKind.Local, value: true, type: false);
            if (symbol is null)
            {
                return;
            }

            symbol.Shape = shape;
            if (value is not { } written)
            {
                return;
            }

            if (isFunction)
            {
                // const OrderRow: FC<OrderRowProps> = ({ order }) => …
                if (tree.Child(i, "type") is { } declared && ComponentProps(declared) is { } props)
                {
                    symbol.Props = _props[written] = props;
                }

                Callable(symbol, written);
            }
            else if (made == "object")
            {
                if (type is null)
                {
                    _owners[written] = symbol;
                }
                // { … } as unknown as Order: nothing says that its keys are an order's.
                else if (shape is not null && (tree.Child(i, "type") is not null || CastOf(written) == type))
                {
                    _written[written] = shape;
                }
            }
            else if (made == "new_expression" && type is null)
            {
                symbol.Shape = ValueShape(written);
            }
            else if (made == "class" && type is null)
            {
                Owns(written, "body", symbol);
            }
        }

        /// <summary>Notes a function's detail and, when it is a component, its props.</summary>
        private void Callable(TsSymbol symbol, int function)
        {
            symbol.Detail = symbol.Name + Signature(function);
            if (symbol.Props is null && tree.Child(function, "parameters") is { } parameters && Named(parameters).Cast<int?>().FirstOrDefault() is { } first && tree.Child(first, "type") is { } type)
            {
                symbol.Props = ShapeOf(type);
                if (symbol.Props is { } props)
                {
                    _props[function] = props;
                }
            }
        }

        private void Parameter(int i, int pattern, Scope outer)
        {
            int list = tree.Nodes[i].Parent;
            if (tree.Nodes[list].Kind == "tuple_type")
            {
                // [name: string]: a label, which nothing can use.
                foreach (int label in ModuleReader.BoundNames(tree, pattern))
                {
                    _taken[label] = true;
                }

                return;
            }

            // The first parameter's type was read with its function, which owns the object type it may be.
            int function = tree.Nodes[list].Parent;
            bool isFirst = Named(list).FirstOrDefault() == i;
            TsShape? shape = isFirst && _props.TryGetValue(function, out TsShape? props) ? props : tree.Child(i, "type") is { } type ? ShapeOf(type) : null;
            Bind(pattern, i, outer, "parameter", CodeSymbolKind.Parameter, shape);

            // constructor(private readonly client: ApiClient)
            if (tree.Nodes[pattern].Kind == "identifier" && tree.Children(i).Any(c => tree.Nodes[c].Kind is "accessibility_modifier" or "readonly" or "override_modifier")
                && _owners.GetValueOrDefault(tree.Nodes[function].Parent) is { } owner && !owner.Members.ContainsKey(Text(pattern))
                && file.Symbols.Count > 0 && file.Symbols[^1] is { } parameter && parameter.Places[0].Start == tree.Nodes[pattern].Start)
            {
                owner.Members[parameter.Name] = parameter;
                parameter.Container = owner.Id;
            }
        }

        private void Import(int statement, Scope outer)
        {
            string? from = null;
            foreach (int part in Named(statement))
            {
                from ??= tree.Nodes[part].Field == "source" ? Specifier(part) : tree.Child(part, "source") is { } source ? Specifier(source) : null;
            }

            foreach (int part in Named(statement).Where(p => tree.Nodes[p].Kind is "import_clause" or "import_require_clause"))
            {
                foreach (int bound in Named(part))
                {
                    switch (tree.Nodes[bound].Kind)
                    {
                        case "identifier":
                            Imported(bound, tree.Nodes[part].Kind == "import_clause" ? ModuleReader.Default : "*");
                            break;
                        case "namespace_import":
                            foreach (int all in Named(bound).Where(c => tree.Nodes[c].Kind == "identifier"))
                            {
                                Imported(all, "*");
                            }

                            break;
                        case "named_imports":
                            foreach (int specifier in Named(bound).Where(c => tree.Nodes[c].Kind == "import_specifier"))
                            {
                                if (tree.Child(specifier, "name") is not { } name)
                                {
                                    continue;
                                }

                                string there = ModuleReader.Literal(tree, name)?.Text ?? Text(name);
                                if (tree.Child(specifier, "alias") is { } alias)
                                {
                                    Pass(name, from, there);
                                    Imported(alias, there);
                                }
                                else
                                {
                                    Imported(name, there);
                                }
                            }

                            break;
                    }
                }
            }

            void Imported(int name, string there)
            {
                TsModuleName? module = from is null ? null : new TsModuleName(from, there);
                Add(name, statement, outer, "import", CodeSymbolKind.Unknown, value: true, type: true, module);
                Pass(name, from, there);
            }
        }

        private void Export(int statement, Scope outer)
        {
            string? from = tree.Child(statement, "source") is { } source ? Specifier(source) : null;
            foreach (int part in Named(statement))
            {
                switch (tree.Nodes[part].Kind)
                {
                    case "namespace_export":
                        foreach (int name in Named(part))
                        {
                            Pass(name, from, "*");
                        }

                        break;
                    case "export_clause" when from is not null || tree.Child(statement, "source") is not null:
                        foreach (int specifier in Named(part).Where(c => tree.Nodes[c].Kind == "export_specifier"))
                        {
                            if (tree.Child(specifier, "name") is not { } name)
                            {
                                continue;
                            }

                            string there = ModuleReader.Literal(tree, name)?.Text ?? Text(name);
                            Pass(name, from, there);
                            if (tree.Child(specifier, "alias") is { } alias)
                            {
                                Pass(alias, from, there);
                            }
                        }

                        break;
                    case "export_clause":
                        // export { a as b }: the alias is no use of anything here.
                        foreach (int alias in Named(part).Select(s => tree.Child(s, "alias")).OfType<int>())
                        {
                            _taken[alias] = true;
                        }

                        break;
                }
            }

            // An unnamed default export is still something others import.
            int? value = tree.Child(statement, "value") ?? tree.Child(statement, "declaration");
            if (value is { } made && tree.Children(statement).Cast<int?>().FirstOrDefault(c => tree.Nodes[c!.Value].Kind == ModuleReader.Default) is { } word
                && tree.Nodes[made].Kind != "identifier" && tree.Child(made, "name") is null && outer.Parent is null && !outer.Values!.ContainsKey(ModuleReader.Default))
            {
                TsSymbol symbol = New(ModuleReader.Default, word, statement, "export", tree.Nodes[made].Kind is "arrow_function" or "function_expression" or "function_declaration" ? CodeSymbolKind.Method : CodeSymbolKind.Constant, isTop: true, -1, null);
                outer.Values[ModuleReader.Default] = symbol;
                if (tree.Child(made, "parameters") is not null)
                {
                    Callable(symbol, made);
                }
                else if (Unwrapped(made) is var plain && tree.Nodes[plain].Kind == "object")
                {
                    _owners[plain] = symbol;
                }
            }
        }

        private void Pass(int name, string? from, string there)
        {
            _taken[name] = true;
            if (from is not null)
            {
                _names.Add(new TsName(tree.Nodes[name].Start, Length(name)) { Module = new TsModuleName(from, there) });
            }
        }

        private string? Specifier(int source)
        {
            if (ModuleReader.Literal(tree, source) is not { } literal)
            {
                return null;
            }

            file.Specifiers.Add((literal.Start, literal.Text.Length));
            return literal.Text;
        }

        private void CallSite(int call, TypeScriptNode node)
        {
            if ((tree.Child(call, "function") ?? tree.Child(call, "constructor")) is not { } callee)
            {
                return;
            }

            int[] arguments = tree.Child(call, "arguments") is { } list ? [.. Named(list)] : [];
            if (arguments.Length > 0 && (tree.Nodes[callee].Kind == "import" || tree.TextOf(callee) is "require"))
            {
                Specifier(arguments[0]);
                return;
            }

            if (arguments.Length > 0 && tree.Nodes[arguments[0]].Kind == "object")
            {
                arguments = [.. Named(arguments[0]).Where(p => tree.Child(p, "key") is { } key && tree.TextOf(key) is "url").Select(p => tree.Child(p, "value")).OfType<int>().Take(1)];
            }

            // A word alone is an address to client.get('orders'); to useGet('orders', url) it is any name.
            bool isMember = tree.Nodes[callee].Kind != "identifier";
            (int, int)[] texts = [.. arguments.Where(a => tree.Nodes[a].Kind is "string" or "template_string" && Length(a) > 2 && (isMember || tree.TextOf(a).Contains('/')))
                .Select(a => (tree.Nodes[a].Start + 1, Length(a) - 2))];
            file.Calls.TryAdd(node.End, new TsCallSite(tree.Nodes[callee].Start, Length(callee), texts));
        }

        private void Member(int i, TypeScriptNode node)
        {
            int? key = node.Kind is "shorthand_property_identifier" or "property_identifier" ? i : tree.Child(i, "name") ?? tree.Child(i, "key") ?? tree.Child(i, "property");
            if (node.Kind == "method_definition" && tree.Nodes[node.Parent].Kind == "object")
            {
                _this[i] = _owners.GetValueOrDefault(node.Parent);
            }

            if (key is not { } name || !IsMemberName(name))
            {
                return;
            }

            string text = MemberText(name);
            if (_written.TryGetValue(node.Parent, out TsShape? shape))
            {
                // const order: Order = { id: 1 }
                _names.Add(new TsName(tree.Nodes[name].Start, Length(name)) { Owner = shape });
                return;
            }

            _owners.TryGetValue(node.Parent, out TsSymbol? owner);
            bool isMethod = node.Kind is "method_definition" or "method_signature" or "abstract_method_signature";
            int? value = tree.Child(i, "value") is { } v ? Unwrapped(v) : null;
            bool isFunction = isMethod || (value is { } f && tree.Nodes[f].Kind is "arrow_function" or "function_expression");
            CodeSymbolKind kind = tree.Nodes[node.Parent].Kind == "enum_body" ? CodeSymbolKind.EnumMember
                : isMethod && text == "constructor" ? CodeSymbolKind.Constructor
                : isMethod && tree.Children(i).Any(c => tree.Nodes[c].Kind is "get" or "set") ? CodeSymbolKind.Property
                : isFunction ? CodeSymbolKind.Method : CodeSymbolKind.Property;
            string word = kind switch
            {
                CodeSymbolKind.EnumMember => "enum member",
                CodeSymbolKind.Constructor => "constructor",
                CodeSymbolKind.Method => "method",
                _ => "property",
            };

            TsSpan span = Span(name, i, tree.Child(i, "body") is not null || !isMethod);
            Dictionary<string, TsSymbol>? members = owner is null ? null : tree.Nodes[node.Parent].Kind == "class_body" && IsStatic(i) ? owner.Others ??= new(StringComparer.Ordinal) : owner.Members;
            if (members is not null && members.TryGetValue(text, out TsSymbol? known))
            {
                Also(known, span);
                return;
            }

            TsSymbol symbol = New(text, name, i, word, kind, isTop: false, owner?.Id ?? -1, null);
            symbol.Places[0] = span;
            if (members is not null)
            {
                members[text] = symbol;
            }

            // Only a namespace's or an enum's members are names on their own.
            if (kind == CodeSymbolKind.EnumMember)
            {
                (_inside[node.Parent].Values ??= new(StringComparer.Ordinal)).TryAdd(text, symbol);
            }

            int? type = tree.Child(i, "type") ?? (tree.Child(i, "value") is { } given ? Cast(given) : null);
            symbol.Shape = type is { } t ? ShapeOf(t) : null;
            symbol.Detail = isMethod ? text + Signature(i) : value is { } arrow && isFunction ? text + Signature(arrow) : text + Annotation(i);
            if (value is { } inner && type is null)
            {
                if (tree.Nodes[inner].Kind == "object")
                {
                    _owners[inner] = symbol;
                }
                else if (tree.Nodes[inner].Kind == "new_expression")
                {
                    symbol.Shape = ValueShape(inner);
                }
            }
        }

        // Declaring

        private TsSymbol? Declared(int node, int whole, Scope scope, string word, CodeSymbolKind kind, bool value, bool type) =>
            tree.Child(node, "name") is { } name && tree.Nodes[name].Kind is "identifier" or "type_identifier" ? Add(tree.Child(node, "name")!.Value, whole, scope, word, kind, value, type) : null;

        private TsSymbol? Add(int name, int whole, Scope scope, string word, CodeSymbolKind kind, bool value, bool type, TsModuleName? import = null)
        {
            _taken[name] = true;
            string text = Text(name);
            if (text.Length == 0)
            {
                return null;
            }

            // function f(x) { var x; }: both are the parameter.
            if (word == "var" && scope.Parent is { } around && around.Values?.GetValueOrDefault(text) is { Kind: CodeSymbolKind.Parameter })
            {
                scope = around;
            }

            TsSymbol? known = (value ? scope.Values?.GetValueOrDefault(text) : null) ?? (type ? scope.Types?.GetValueOrDefault(text) : null);
            if (known is not null && known.Word != "import")
            {
                Also(known, Span(name, whole, HasBody(whole)));
                if (value)
                {
                    (scope.Values ??= new(StringComparer.Ordinal)).TryAdd(text, known);
                }

                if (type)
                {
                    (scope.Types ??= new(StringComparer.Ordinal)).TryAdd(text, known);
                }

                return known;
            }

            // What a namespace holds is its member too.
            TsSymbol? space = kind is CodeSymbolKind.Parameter or CodeSymbolKind.TypeParameter ? null : SpaceAround(tree.Nodes[whole].Parent);
            TsSymbol symbol = New(text, name, whole, word, kind, scope.Parent is null, space?.Id ?? -1, import);
            if (space is not null)
            {
                (value ? space.Members : space.Others ??= new(StringComparer.Ordinal)).TryAdd(text, symbol);
                if (value && type)
                {
                    (space.Others ??= new(StringComparer.Ordinal)).TryAdd(text, symbol);
                }
            }

            if (value)
            {
                (scope.Values ??= new(StringComparer.Ordinal))[text] = symbol;
            }

            if (type)
            {
                (scope.Types ??= new(StringComparer.Ordinal))[text] = symbol;
            }

            return symbol;
        }

        private TsSymbol? SpaceAround(int node)
        {
            while (tree.Nodes[node].Kind is "lexical_declaration" or "variable_declaration" or "export_statement")
            {
                node = tree.Nodes[node].Parent;
            }

            return _owners.GetValueOrDefault(node) is { Kind: CodeSymbolKind.Namespace } owner ? owner : null;
        }

        private TsSymbol New(string text, int name, int whole, string word, CodeSymbolKind kind, bool isTop, int container, TsModuleName? import)
        {
            TsSymbol symbol = new(file.Symbols.Count, text, word, kind, Span(name, whole, HasBody(whole)))
            {
                IsTopLevel = isTop,
                Container = container,
                Import = import,
                Comment = kind is CodeSymbolKind.Parameter or CodeSymbolKind.TypeParameter || import is not null ? "" : CommentAbove(whole),
                Detail = word switch
                {
                    "class" or "interface" => Header(name, tree.Child(whole, "body")),
                    "type" => Header(name, null, whole),
                    "import" or "enum" or "namespace" or "export" or "type parameter" => text,
                    _ => text + Annotation(whole),
                },
            };
            file.Symbols.Add(symbol);
            return symbol;
        }

        private TsSymbol Unnamed(int whole, CodeSymbolKind kind)
        {
            TypeScriptNode node = tree.Nodes[whole];
            TsSymbol symbol = new(file.Symbols.Count, "", "", kind, new TsSpan(node.Start, 0, node.Start, node.End));
            file.Symbols.Add(symbol);
            return symbol;
        }

        private static void Also(TsSymbol symbol, TsSpan span)
        {
            // An overload's body is where its reader wants to go.
            symbol.Places.Insert(span.HasBody && !symbol.Places[0].HasBody ? 0 : symbol.Places.Count, span);
        }

        private bool HasBody(int whole) => tree.Nodes[whole].Kind is not ("function_signature" or "method_signature" or "abstract_method_signature");

        /// <summary>The names a pattern binds; <paramref name="from"/> is what an object pattern takes them out of.</summary>
        private void Bind(int pattern, int whole, Scope scope, string word, CodeSymbolKind kind, TsShape? from)
        {
            switch (tree.Nodes[pattern].Kind)
            {
                case "identifier" or "shorthand_property_identifier_pattern":
                    if (Add(pattern, whole, scope, word, kind, value: true, type: false) is { } symbol)
                    {
                        symbol.Shape ??= from;
                    }

                    break;
                case "assignment_pattern" or "object_assignment_pattern" when tree.Child(pattern, "left") is { } left:
                    if (tree.Nodes[left].Kind == "shorthand_property_identifier_pattern")
                    {
                        from = Taken(left, from);
                    }

                    Bind(left, whole, scope, word, kind, from);
                    break;
                case "object_pattern":
                    foreach (int entry in Named(pattern))
                    {
                        if (tree.Nodes[entry].Kind == "shorthand_property_identifier_pattern")
                        {
                            Bind(entry, whole, scope, word, kind, Taken(entry, from));
                        }
                        else if (tree.Nodes[entry].Kind == "pair_pattern" && tree.Child(entry, "value") is { } value)
                        {
                            Bind(value, whole, scope, word, kind, tree.Child(entry, "key") is { } key && IsMemberName(key) ? Taken(key, from) : null);
                        }
                        else
                        {
                            Bind(entry, whole, scope, word, kind, tree.Nodes[entry].Kind == "object_assignment_pattern" ? from : null);
                        }
                    }

                    break;
                case "array_pattern" or "rest_pattern":
                    foreach (int entry in Named(pattern))
                    {
                        Bind(entry, whole, scope, word, kind, null);
                    }

                    break;
            }

            // { order }: OrderRowProps reads that member, and what it binds is of the member's type.
            TsShape? Taken(int key, TsShape? shape)
            {
                if (shape is null)
                {
                    return null;
                }

                _names.Add(new TsName(tree.Nodes[key].Start, Length(key)) { Owner = shape });
                return new TsShape([tree.Nodes[key].Start], IsValue: true);
            }
        }

        private void Owns(int node, string field, TsSymbol symbol)
        {
            if (tree.Child(node, field) is { } body)
            {
                _owners.TryAdd(body, symbol);
            }
        }

        // Types, as written

        private static TsShape? Join(TsShape? shape, IEnumerable<TsShape?> more)
        {
            TsShape[] all = [.. more.Prepend(shape).OfType<TsShape>()];
            return all.Length == 0 ? null : new TsShape([.. all.SelectMany(s => s.Names)], all.Select(s => s.Symbol).FirstOrDefault(s => s >= 0, -1));
        }

        /// <summary>The names a type is written with. An object type's members go to <paramref name="owner"/>, or to a symbol of their own.</summary>
        private TsShape? ShapeOf(int type, TsSymbol? owner = null)
        {
            switch (tree.Nodes[type].Kind)
            {
                case "type_annotation" or "parenthesized_type" or "readonly_type":
                    return Named(type).Cast<int?>().FirstOrDefault() is { } inner ? ShapeOf(inner, owner) : null;
                case "type_identifier" or "identifier":
                    return new TsShape([tree.Nodes[type].Start]);
                case "generic_type" or "nested_type_identifier" when tree.Child(type, "name") is { } name:
                    return ShapeOf(tree.Nodes[name].Kind == "nested_type_identifier" ? tree.Child(name, "name") ?? name : name);
                case "object_type":
                    if (_owners.TryGetValue(type, out TsSymbol? already))
                    {
                        return new TsShape([], already.Id);
                    }

                    _owners[type] = owner ??= Unnamed(type, CodeSymbolKind.TypeAlias);
                    return new TsShape([], owner.Id);
                case "intersection_type":
                    owner ??= Unnamed(type, CodeSymbolKind.TypeAlias);
                    return Join(null, Named(type).Select(t => ShapeOf(t, owner)));
                case "union_type":
                    // Order | undefined is an Order; Order | Draft is neither.
                    int[] real = [.. Named(type).Where(t => tree.TextOf(t) is not ("null" or "undefined"))];
                    return real is [int only] ? ShapeOf(only, owner) : null;
                default:
                    return null;
            }
        }

        /// <summary><c>FC&lt;OrderRowProps&gt;</c>, <c>React.FunctionComponent&lt;Props&gt;</c>.</summary>
        private TsShape? ComponentProps(int annotation)
        {
            int type = Named(annotation).FirstOrDefault();
            return type > 0 && tree.Nodes[type].Kind == "generic_type" && tree.Child(type, "name") is { } name && Text(name).Split('.')[^1] is "FC" or "FunctionComponent" or "VFC"
                && tree.Child(type, "type_arguments") is { } given && Named(given).Cast<int?>().FirstOrDefault() is { } first ? ShapeOf(first) : null;
        }

        /// <summary>What members are read from an expression: a name, a member, <c>this</c>, <c>new Client()</c>, <c>(x as Order)</c>.</summary>
        private TsShape? ValueShape(int node)
        {
            // What satisfies a type keeps its own.
            while (tree.Nodes[node].Kind is "parenthesized_expression" or "non_null_expression" or "satisfies_expression" && Named(node).Cast<int?>().FirstOrDefault() is { } inner)
            {
                node = inner;
            }

            return tree.Nodes[node].Kind switch
            {
                "identifier" => new TsShape([tree.Nodes[node].Start], IsValue: true),
                "this" => _this[node] is { } own ? new TsShape([], own.Id, !own.IsClass || _isStatic[node]) : null,
                "super" => _this[node]?.Shape is { } above ? above with { IsValue = _isStatic[node] } : null,
                "member_expression" or "nested_identifier" when tree.Child(node, "property") is { } property => new TsShape([tree.Nodes[property].Start], IsValue: true),
                "new_expression" when tree.Child(node, "constructor") is { } type && ValueShape(type) is { } made => made with { IsValue = false },
                "as_expression" when Named(node).ToArray() is [_, var type] => ShapeOf(type),
                _ => null,
            };
        }

        // Text

        private int Unwrapped(int node)
        {
            while (tree.Nodes[node].Kind is "as_expression" or "satisfies_expression" or "non_null_expression" or "parenthesized_expression" && Named(node).Cast<int?>().FirstOrDefault() is { } inner)
            {
                node = inner;
            }

            return node;
        }

        private string Signature(int function)
        {
            int? parameters = tree.Child(function, "parameters") ?? tree.Child(function, "parameter");
            if (parameters is not { } from)
            {
                return "";
            }

            int to = tree.Child(function, "return_type") ?? from;
            string text = Short(tree.Nodes[tree.Child(function, "type_parameters") ?? from].Start, tree.Nodes[to].End);
            return text.StartsWith('(') || text.StartsWith('<') ? text : $"({text})";
        }

        private string Annotation(int node) => tree.Nodes[node].Kind is "variable_declarator" or "required_parameter" or "optional_parameter" or "property_signature" or "public_field_definition"
            && tree.Child(node, "type") is { } type ? (tree.Children(node).Any(c => tree.Nodes[c].Kind == "?") || tree.Nodes[node].Kind == "optional_parameter" ? "?" : "") + Short(tree.Nodes[type].Start, tree.Nodes[type].End) : "";

        private string Header(int name, int? body, int whole = 0) => Short(tree.Nodes[name].Start, body is { } b ? tree.Nodes[b].Start : tree.Nodes[whole].End).TrimEnd(';');

        private string Short(int start, int end)
        {
            // Room for the spaces that go.
            bool isCut = end - start > MaxDetail * 4;
            string text = Spaces().Replace(tree.Text[start..(isCut ? start + (MaxDetail * 4) : end)], " ").Trim();
            return text.Length > MaxDetail ? text[..MaxDetail] + "…" : isCut ? text + "…" : text;
        }

        private string CommentAbove(int whole)
        {
            // The comment is above the statement a declaration is the last part of: export const x = …
            int node = whole;
            while (tree.Nodes[node].Parent is > 0 and var parent && tree.Nodes[parent].Kind is "export_statement" or "lexical_declaration" or "variable_declaration" or "ambient_declaration" or "expression_statement")
            {
                node = parent;
            }

            int end = tree.Nodes[node].Start;
            while (end > 0 && char.IsWhiteSpace(tree.Text[end - 1]))
            {
                end--;
            }

            if (!tree.Text.AsSpan(0, end).EndsWith("*/", StringComparison.Ordinal))
            {
                return "";
            }

            int start = tree.Text.LastIndexOf("/*", end - 1, end, StringComparison.Ordinal);
            return start >= 0 && start + 4 < end && tree.Text[start + 2] == '*' ? tree.Text[start..end] : "";
        }

        private bool IsMemberName(int node) => tree.Nodes[node].Kind is "property_identifier" or "private_property_identifier" or "shorthand_property_identifier" || ModuleReader.Literal(tree, node) is { Text.Length: > 0 };

        private string MemberText(int node) => ModuleReader.Literal(tree, node)?.Text ?? Text(node);

        private TsSpan Span(int name, int whole, bool hasBody) => new(tree.Nodes[name].Start, Length(name), tree.Nodes[whole].Start, tree.Nodes[whole].End, hasBody);

        private int Length(int node) => tree.Nodes[node].End - tree.Nodes[node].Start;

        private string Text(int node) => tree.TextOf(node).ToString();

        private IEnumerable<int> Named(int node) => tree.Children(node).Where(c => tree.Nodes[c].IsNamed && tree.Nodes[c].Kind != "comment");
    }
}
