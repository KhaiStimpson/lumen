using Acornima;
using Acornima.Ast;

namespace Lumen.Roslyn.Symbols.Web;

/// <summary>A name a script declares: a function, class, method, variable, parameter or import binding.</summary>
internal sealed record ScriptDeclaration(int Id, int Start, int Length, string Name, CodeSymbolKind Kind);

/// <summary>A use of a declaration of the same script (<see cref="Declaration"/> is its id).</summary>
internal sealed record ScriptReference(int Start, int Length, int Declaration);

/// <summary>
/// One segment of a dotted global (<c>OrderLines</c> in <c>Shop.OrderLines.render</c>) with the name up to it, used or
/// defined; jQuery plugins are "$.fn.name". Resolved across scripts by the slicer's rules.
/// </summary>
internal sealed record ScriptGlobal(int Start, int Length, string Name, bool IsDefinition);

/// <summary>A module specifier (<c>'./x.js'</c>) and the local bindings it brings in (imported name → declaration id).</summary>
internal sealed record ScriptImport(int Start, int Length, string Spec, IReadOnlyList<(string Imported, int Declaration)> Bindings);

/// <summary>An exported name and the declaration behind it (-1 for an anonymous default export).</summary>
internal sealed record ScriptExport(string Name, int Declaration, int Start, int Length);

/// <summary>An outline entry by offsets; <see cref="End"/> is the end of the whole declaration.</summary>
internal sealed record ScriptOutline(string Name, CodeSymbolKind Kind, int Start, int Length, int End, int Depth, string Detail);

/// <summary>
/// What one script says about its names: declarations with JavaScript's scoping
/// (function-scoped <c>var</c> and hoisted functions, block-scoped <c>let</c>, <c>const</c> and classes, parameters,
/// catch bindings, named function expressions), the references to each, dotted globals and jQuery plugins, imports and
/// exports, an outline and fold ranges. Parsed with Acornima (tolerant); no type inference. Offsets are into the text
/// given, so an inline script in a view keeps the view's positions.
/// </summary>
internal sealed class ScriptModel
{
    private static readonly HashSet<string> BuiltInRoots = new(StringComparer.Ordinal)
    {
        "Object", "Math", "JSON", "Array", "String", "Number", "Boolean", "Date", "Promise", "Symbol", "Reflect", "Intl", "Element",
        "Document", "HTMLElement", "Node", "Event", "Error", "RegExp", "Map", "Set", "URL", "Function", "Proxy", "Atomics", "BigInt",
    };

    public List<ScriptDeclaration> Declarations { get; } = [];

    public List<ScriptReference> References { get; } = [];

    public List<ScriptGlobal> Globals { get; } = [];

    public List<ScriptImport> Imports { get; } = [];

    public List<ScriptExport> Exports { get; } = [];

    /// <summary>A declaration a namespace exports under a dotted name (<c>Shop.OrderLines = { render: render }</c>).</summary>
    public List<(int Declaration, string Global)> Aliases { get; } = [];

    public List<ScriptOutline> Outline { get; } = [];

    public List<(int Start, int End, CodeFoldKind Kind, string Label, int MinimumLines)> Folds { get; } = [];

    /// <summary>False when the script couldn't be parsed at all (then only the pattern-based links apply).</summary>
    public bool Parsed { get; private set; }

    public static ScriptModel Empty { get; } = new();

    /// <summary>Analyses <paramref name="text"/>[<paramref name="start"/>, +<paramref name="length"/>).</summary>
    public static ScriptModel Analyze(string text, int start, int length)
    {
        ScriptModel model = new ScriptModel();
        List<(int Start, int End)> comments = new List<(int Start, int End)>();
        ParserOptions options = new ParserOptions
        {
            Tolerant = true,
            AllowReturnOutsideFunction = true,
            AllowImportExportEverywhere = true,
            AllowAwaitOutsideFunction = true,
            EcmaVersion = EcmaVersion.Latest,
            OnComment = (in Comment comment) =>
            {
                if (comment.Kind == CommentKind.Block)
                {
                    comments.Add((comment.Range.Start, comment.Range.End));
                }
            },
        };

        Acornima.Ast.Program? program = null;
        bool looksLikeModule = text.AsSpan(start, length).Contains("import ", StringComparison.Ordinal) || text.AsSpan(start, length).Contains("export ", StringComparison.Ordinal);
        foreach (bool asModule in looksLikeModule ? [true, false] : new[] { false, true })
        {
            comments.Clear();
            try
            {
                Parser parser = new Parser(options);
                program = asModule ? parser.ParseModule(text, start, length) : parser.ParseScript(text, start, length);
                break;
            }
            catch (ParseErrorException)
            {
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IndexOutOfRangeException)
            {
            }
        }

        if (program is null)
        {
            return model;
        }

        model.Parsed = true;
        try
        {
            new Walker(model).Run(program);
        }
        catch (Exception ex) when (ex is InvalidCastException or NullReferenceException or InvalidOperationException or ArgumentException)
        {
            // An AST shape the walker doesn't expect: keep what was found.
        }

        foreach ((int s, int e) in comments)
        {
            model.Folds.Add((s, e, CodeFoldKind.Comment, "/* … */", 2));
        }

        return model;
    }

    private sealed class Scope(Scope? parent, bool isFunction)
    {
        public Scope? Parent { get; } = parent;

        public bool IsFunction { get; } = isFunction;

        public Dictionary<string, int> Names { get; } = new(StringComparer.Ordinal);

        public Scope Function => IsFunction || Parent is null ? this : Parent.Function;
    }

    private sealed class Walker(ScriptModel model)
    {
        private int _depth;

        public void Run(Acornima.Ast.Program program)
        {
            Scope scope = new Scope(null, isFunction: true);
            foreach (Statement statement in program.Body)
            {
                if (statement is ImportDeclaration import)
                {
                    Import(import, scope);
                }
            }

            Hoist(program.Body, scope, scope);
            foreach (Statement statement in program.Body)
            {
                Walk(statement, scope);
            }
        }

        // ---------------------------------------------------------------- declarations

        private int Declare(Scope scope, Identifier id, CodeSymbolKind kind)
        {
            if (scope.Names.TryGetValue(id.Name, out int existing))
            {
                return existing;
            }

            int number = model.Declarations.Count;
            model.Declarations.Add(new ScriptDeclaration(number, id.Start, id.End - id.Start, id.Name, kind));
            scope.Names[id.Name] = number;
            return number;
        }

        /// <summary>Hoisting into a function (or the program): every <c>var</c> below it, its own function declarations and lexical names.</summary>
        private void Hoist(in NodeList<Statement> body, Scope function, Scope block)
        {
            foreach (Statement statement in body)
            {
                HoistVar(statement, function);
            }

            HoistLexical(body, block);
        }

        private void HoistVar(Node? node, Scope function)
        {
            switch (node)
            {
                case null or IFunction or ClassDeclaration or ClassExpression:
                    return;
                case VariableDeclaration { Kind: VariableDeclarationKind.Var } declaration:
                    foreach (VariableDeclarator declarator in declaration.Declarations)
                    {
                        foreach (Identifier id in Bindings(declarator.Id))
                        {
                            Declare(function, id, KindOfInit(declarator.Init));
                        }
                    }

                    return;
            }

            if (node is Expression)
            {
                return;
            }

            foreach (Node child in node.ChildNodes)
            {
                if (child is Statement or VariableDeclaration or SwitchCase or CatchClause)
                {
                    HoistVar(child, function);
                }
            }
        }

        private void HoistLexical(in NodeList<Statement> body, Scope block)
        {
            foreach (Statement statement in body)
            {
                HoistLexicalOne(statement, block);
            }
        }

        private void HoistLexicalOne(Node statement, Scope block)
        {
            switch (statement)
            {
                case VariableDeclaration { Kind: not VariableDeclarationKind.Var } declaration:
                    foreach (VariableDeclarator declarator in declaration.Declarations)
                    {
                        foreach (Identifier id in Bindings(declarator.Id))
                        {
                            Declare(block, id, KindOfInit(declarator.Init));
                        }
                    }

                    break;
                case FunctionDeclaration { Id: { } id }:
                    Declare(block, id, CodeSymbolKind.Method);
                    break;
                case ClassDeclaration { Id: { } id }:
                    Declare(block, id, CodeSymbolKind.Class);
                    break;
                case ExportNamedDeclaration { Declaration: { } inner }:
                    HoistLexicalOne(inner, block);
                    break;
                case ExportDefaultDeclaration { Declaration: FunctionDeclaration or ClassDeclaration } exported:
                    HoistLexicalOne(exported.Declaration, block);
                    break;
            }
        }

        private static CodeSymbolKind KindOfInit(Expression? init) => init switch
        {
            FunctionExpression or ArrowFunctionExpression => CodeSymbolKind.Method,
            ClassExpression => CodeSymbolKind.Class,
            _ => CodeSymbolKind.Local,
        };

        /// <summary>The names a binding pattern declares (<c>{ a, b: [c] }</c> → a, c).</summary>
        private static IEnumerable<Identifier> Bindings(Node? pattern)
        {
            switch (pattern)
            {
                case Identifier id:
                    yield return id;
                    break;
                case ObjectPattern obj:
                    foreach (Node property in obj.Properties)
                    {
                        Node? inner = property switch
                        {
                            Property p => p.Value,
                            RestElement r => r.Argument,
                            _ => null,
                        };
                        foreach (Identifier id in Bindings(inner))
                        {
                            yield return id;
                        }
                    }

                    break;
                case ArrayPattern array:
                    foreach (Node? element in array.Elements)
                    {
                        foreach (Identifier id in Bindings(element))
                        {
                            yield return id;
                        }
                    }

                    break;
                case AssignmentPattern assignment:
                    foreach (Identifier id in Bindings(assignment.Left))
                    {
                        yield return id;
                    }

                    break;
                case RestElement rest:
                    foreach (Identifier id in Bindings(rest.Argument))
                    {
                        yield return id;
                    }

                    break;
            }
        }

        private void Import(ImportDeclaration import, Scope scope)
        {
            List<(string, int)> bindings = new List<(string, int)>();
            foreach (ImportDeclarationSpecifier specifier in import.Specifiers)
            {
                Identifier local = specifier.Local;
                string imported = specifier switch
                {
                    ImportSpecifier s => s.Imported switch { Identifier i => i.Name, StringLiteral l => l.Value, _ => local.Name },
                    ImportDefaultSpecifier => "default",
                    _ => "*",
                };
                bindings.Add((imported, Declare(scope, local, CodeSymbolKind.Local)));
            }

            StringLiteral source = import.Source;
            model.Imports.Add(new ScriptImport(source.Start + 1, Math.Max(0, source.End - source.Start - 2), source.Value, bindings));
        }

        // ---------------------------------------------------------------- the walk

        private void Walk(Node? node, Scope scope)
        {
            switch (node)
            {
                case null:
                    return;
                case Identifier id:
                    Reference(id, scope);
                    return;
                case FunctionDeclaration function:
                    Function(function, scope, function.Id is { } name ? (name.Name, name.Start, name.End - name.Start) : null);
                    return;
                case FunctionExpression or ArrowFunctionExpression:
                    Function((IFunction)node, scope, null);
                    return;
                case ClassDeclaration or ClassExpression:
                    Class((IClass)node, scope, null);
                    return;
                case BlockStatement block when block is not FunctionBody:
                    {
                        Scope inner = new Scope(scope, isFunction: false);
                        HoistLexical(block.Body, inner);
                        foreach (Statement statement in block.Body)
                        {
                            Walk(statement, inner);
                        }

                        Fold(block.Start, block.End, "{…}", minimumLines: 3);
                        return;
                    }

                case ForStatement or ForInStatement or ForOfStatement:
                    {
                        Scope inner = new Scope(scope, isFunction: false);
                        Node? head = node switch
                        {
                            ForStatement f => f.Init,
                            ForInStatement f => f.Left,
                            ForOfStatement f => f.Left,
                            _ => null,
                        };
                        if (head is VariableDeclaration { Kind: not VariableDeclarationKind.Var } declaration)
                        {
                            foreach (VariableDeclarator declarator in declaration.Declarations)
                            {
                                foreach (Identifier id in Bindings(declarator.Id))
                                {
                                    Declare(inner, id, CodeSymbolKind.Local);
                                }
                            }
                        }

                        foreach (Node child in node.ChildNodes)
                        {
                            Walk(child, inner);
                        }

                        return;
                    }

                case CatchClause clause:
                    {
                        Scope inner = new Scope(scope, isFunction: false);
                        foreach (Identifier id in Bindings(clause.Param))
                        {
                            Declare(inner, id, CodeSymbolKind.Local);
                        }

                        Walk(clause.Body, inner);
                        return;
                    }

                case SwitchStatement @switch:
                    {
                        Walk(@switch.Discriminant, scope);
                        Scope inner = new Scope(scope, isFunction: false);
                        foreach (SwitchCase @case in @switch.Cases)
                        {
                            HoistLexical(@case.Consequent, inner);
                        }

                        foreach (SwitchCase @case in @switch.Cases)
                        {
                            Walk(@case.Test, inner);
                            foreach (Statement statement in @case.Consequent)
                            {
                                Walk(statement, inner);
                            }
                        }

                        return;
                    }

                case VariableDeclarator declarator:
                    Pattern(declarator.Id, scope);
                    if (declarator.Id is Identifier named && declarator.Init is FunctionExpression or ArrowFunctionExpression)
                    {
                        Function((IFunction)declarator.Init, scope, (named.Name, named.Start, named.End - named.Start));
                    }
                    else if (declarator.Id is Identifier namedClass && declarator.Init is ClassExpression classExpression)
                    {
                        Class(classExpression, scope, (namedClass.Name, namedClass.Start, namedClass.End - namedClass.Start));
                    }
                    else if (declarator.Id is Identifier namedObject && declarator.Init is ObjectExpression literal && _depth == 0)
                    {
                        ObjectLiteral(literal, scope, namedObject.Name, namedObject.Start, namedObject.End - namedObject.Start, null);
                    }
                    else
                    {
                        Walk(declarator.Init, scope);
                    }

                    return;
                case MemberExpression member:
                    Member(member, scope);
                    return;
                case AssignmentExpression assignment:
                    Assignment(assignment, scope);
                    return;
                case CallExpression call:
                    Call(call, scope);
                    return;
                case ObjectExpression literal:
                    ObjectLiteral(literal, scope, null, 0, 0, null);
                    return;
                case Property property:
                    if (property.Computed)
                    {
                        Walk(property.Key, scope);
                    }

                    Walk(property.Value, scope);
                    return;
                case MethodDefinition or PropertyDefinition:
                    {
                        ClassProperty element = (ClassProperty)node;
                        if (element.Computed)
                        {
                            Walk(element.Key, scope);
                        }

                        Walk(element.Value, scope);
                        return;
                    }

                case LabeledStatement labeled:
                    Walk(labeled.Body, scope);
                    return;
                case BreakStatement or ContinueStatement:
                    return;
                case ImportDeclaration:
                    return;
                case ExportNamedDeclaration export:
                    Export(export, scope);
                    return;
                case ExportDefaultDeclaration export:
                    {
                        StatementOrExpression declaration = export.Declaration;
                        Identifier? id = declaration switch
                        {
                            FunctionDeclaration { Id: { } f } => f,
                            ClassDeclaration { Id: { } c } => c,
                            Identifier i => i,
                            _ => null,
                        };
                        int target = id is not null && Resolve(id.Name, scope) is { } found ? found : -1;
                        model.Exports.Add(new ScriptExport("default", target, declaration.Start, Math.Min(7, declaration.End - declaration.Start)));
                        Walk(declaration, scope);
                        return;
                    }

                case ExportAllDeclaration all:
                    model.Imports.Add(new ScriptImport(all.Source.Start + 1, Math.Max(0, all.Source.End - all.Source.Start - 2), all.Source.Value, []));
                    return;
                case ImportExpression dynamicImport:
                    if (dynamicImport.Source is StringLiteral spec)
                    {
                        model.Imports.Add(new ScriptImport(spec.Start + 1, Math.Max(0, spec.End - spec.Start - 2), spec.Value, []));
                    }

                    return;
                case ArrayExpression array:
                    foreach (Node child in node.ChildNodes)
                    {
                        Walk(child, scope);
                    }

                    Fold(array.Start, array.End, "[…]", minimumLines: 3);
                    return;
            }

            foreach (Node child in node.ChildNodes)
            {
                Walk(child, scope);
            }
        }

        /// <summary>A binding pattern: its names are declared already; default values and computed keys are expressions.</summary>
        private void Pattern(Node? pattern, Scope scope)
        {
            switch (pattern)
            {
                case ObjectPattern obj:
                    foreach (Node property in obj.Properties)
                    {
                        if (property is Property { Computed: true } p)
                        {
                            Walk(p.Key, scope);
                        }

                        Pattern(property switch { Property p2 => p2.Value, RestElement r => r.Argument, _ => null }, scope);
                    }

                    break;
                case ArrayPattern array:
                    foreach (Node? element in array.Elements)
                    {
                        Pattern(element, scope);
                    }

                    break;
                case AssignmentPattern assignment:
                    Pattern(assignment.Left, scope);
                    Walk(assignment.Right, scope);
                    break;
                case RestElement rest:
                    Pattern(rest.Argument, scope);
                    break;
                case MemberExpression member:
                    Member(member, scope);
                    break;
            }
        }

        private void Function(IFunction function, Scope scope, (string Name, int Start, int Length)? outlineName)
        {
            Node node = (Node)function;
            Scope outer = scope;
            if (function is FunctionExpression { Id: { } ownName })
            {
                // A named function expression sees its own name.
                outer = new Scope(scope, isFunction: false);
                Declare(outer, ownName, CodeSymbolKind.Method);
                outlineName ??= (ownName.Name, ownName.Start, ownName.End - ownName.Start);
            }

            Scope inner = new Scope(outer, isFunction: true);
            foreach (Node parameter in function.Params)
            {
                foreach (Identifier id in Bindings(parameter))
                {
                    Declare(inner, id, CodeSymbolKind.Parameter);
                }
            }

            bool entered = false;
            if (outlineName is { } name)
            {
                model.Outline.Add(new ScriptOutline(name.Name, CodeSymbolKind.Method, name.Start, name.Length, node.End, _depth, name.Name + "(" + string.Join(", ", function.Params.Select(ParameterName)) + ")"));
                _depth++;
                entered = true;
            }

            foreach (Node parameter in function.Params)
            {
                Pattern(parameter, inner);
            }

            if (function.Body is FunctionBody body)
            {
                Hoist(body.Body, inner, inner);
                foreach (Statement statement in body.Body)
                {
                    Walk(statement, inner);
                }

                Fold(body.Start, body.End, "{…}", minimumLines: 2);
            }
            else
            {
                Walk(function.Body, inner);
            }

            if (entered)
            {
                _depth--;
            }
        }

        private static string ParameterName(Node parameter) => parameter switch
        {
            Identifier id => id.Name,
            AssignmentPattern { Left: Identifier id } => id.Name,
            RestElement { Argument: Identifier id } => "..." + id.Name,
            _ => "…",
        };

        private void Class(IClass @class, Scope scope, (string Name, int Start, int Length)? outlineName)
        {
            Node node = (Node)@class;
            Walk(@class.SuperClass, scope);
            Scope inner = new Scope(scope, isFunction: false);
            if (@class is ClassExpression { Id: { } ownName })
            {
                Declare(inner, ownName, CodeSymbolKind.Class);
            }

            if (@class.Id is { } id)
            {
                outlineName ??= (id.Name, id.Start, id.End - id.Start);
            }

            bool entered = false;
            if (outlineName is { } name)
            {
                model.Outline.Add(new ScriptOutline(name.Name, CodeSymbolKind.Class, name.Start, name.Length, node.End, _depth, "class " + name.Name));
                _depth++;
                entered = true;
            }

            foreach (Node element in @class.Body.Body)
            {
                if (element is MethodDefinition { Key: Identifier key } method && !method.Computed)
                {
                    CodeSymbolKind kind = method.Kind switch
                    {
                        PropertyKind.Constructor => CodeSymbolKind.Constructor,
                        PropertyKind.Get or PropertyKind.Set => CodeSymbolKind.Property,
                        _ => CodeSymbolKind.Method,
                    };
                    model.Outline.Add(new ScriptOutline(key.Name, kind, key.Start, key.End - key.Start, method.End, _depth, key.Name + "(" + string.Join(", ", method.Value.Params.Select(ParameterName)) + ")"));
                    _depth++;
                    Function(method.Value, inner, null);
                    _depth--;
                }
                else
                {
                    Walk(element, inner);
                }
            }

            Fold(@class.Body.Start, @class.Body.End, "{…}", minimumLines: 2);
            if (entered)
            {
                _depth--;
            }
        }

        private void Export(ExportNamedDeclaration export, Scope scope)
        {
            if (export.Source is { } source)
            {
                model.Imports.Add(new ScriptImport(source.Start + 1, Math.Max(0, source.End - source.Start - 2), source.Value, []));
                return;
            }

            switch (export.Declaration)
            {
                case FunctionDeclaration { Id: { } f }:
                    model.Exports.Add(new ScriptExport(f.Name, Resolve(f.Name, scope) ?? -1, f.Start, f.End - f.Start));
                    break;
                case ClassDeclaration { Id: { } c }:
                    model.Exports.Add(new ScriptExport(c.Name, Resolve(c.Name, scope) ?? -1, c.Start, c.End - c.Start));
                    break;
                case VariableDeclaration variables:
                    foreach (Identifier id in variables.Declarations.SelectMany(d => Bindings(d.Id)))
                    {
                        model.Exports.Add(new ScriptExport(id.Name, Resolve(id.Name, scope) ?? -1, id.Start, id.End - id.Start));
                    }

                    break;
            }

            Walk(export.Declaration, scope);
            foreach (ExportSpecifier specifier in export.Specifiers)
            {
                if (specifier.Local is Identifier local)
                {
                    Reference(local, scope);
                    string exported = specifier.Exported switch { Identifier e => e.Name, StringLiteral s => s.Value, _ => local.Name };
                    model.Exports.Add(new ScriptExport(exported, Resolve(local.Name, scope) ?? -1, local.Start, local.End - local.Start));
                }
            }
        }

        private static int? Resolve(string name, Scope scope)
        {
            for (Scope? s = scope; s is not null; s = s.Parent)
            {
                if (s.Names.TryGetValue(name, out int id))
                {
                    return id;
                }
            }

            return null;
        }

        private void Reference(Identifier id, Scope scope)
        {
            if (Resolve(id.Name, scope) is { } declaration)
            {
                ScriptDeclaration declared = model.Declarations[declaration];
                if (declared.Start != id.Start)
                {
                    model.References.Add(new ScriptReference(id.Start, id.End - id.Start, declaration));
                }
            }
        }

        // ---------------------------------------------------------------- globals and plugins

        /// <summary>"Shop.OrderLines.render" for a chain under a capitalised root (or window.X), with each segment's span.</summary>
        private static List<(string Name, int Start, int Length)>? Dotted(Expression expression)
        {
            List<(string Name, int Start, int Length)> parts = new List<(string Name, int Start, int Length)>();
            Expression current = expression;
            while (current is MemberExpression { Computed: false, Property: Identifier property } member)
            {
                parts.Add((property.Name, property.Start, property.End - property.Start));
                current = member.Object;
            }

            if (current is not Identifier root)
            {
                return null;
            }

            parts.Add((root.Name, root.Start, root.End - root.Start));
            parts.Reverse();
            if (parts[0].Name == "window" && parts.Count > 1)
            {
                parts.RemoveAt(0);
            }

            if (parts[0].Name is "$" or "jQuery" && parts.Count >= 3 && parts[1].Name == "fn")
            {
                return [("$.fn." + parts[2].Name, parts[2].Start, parts[2].Length)];
            }

            if (parts.Count < 2 || parts[0].Name.Length == 0 || !char.IsUpper(parts[0].Name[0]) || BuiltInRoots.Contains(parts[0].Name))
            {
                return null;
            }

            List<(string, int, int)> named = new List<(string, int, int)>();
            string prefix = parts[0].Name;
            for (int i = 1; i < parts.Count; i++)
            {
                prefix += "." + parts[i].Name;
                named.Add((prefix, parts[i].Start, parts[i].Length));
            }

            return named;
        }

        private void Member(MemberExpression member, Scope scope)
        {
            // The outermost member of a chain records the chain's dotted segments once.
            if (Dotted(member) is { } dotted)
            {
                foreach ((string name, int start, int length) in dotted)
                {
                    if (!model.Globals.Any(g => g.Start == start))
                    {
                        model.Globals.Add(new ScriptGlobal(start, length, name, IsDefinition: false));
                    }
                }
            }

            Walk(member.Object, scope);
            if (member.Computed)
            {
                Walk(member.Property, scope);
            }
        }

        private void Assignment(AssignmentExpression assignment, Scope scope)
        {
            if (assignment.Left is MemberExpression target && Dotted(target) is { Count: > 0 } dotted)
            {
                (string name, int start, int length) = dotted[^1];
                model.Globals.Add(new ScriptGlobal(start, length, name, IsDefinition: true));
                Walk(target.Object, scope);
                switch (assignment.Right)
                {
                    case FunctionExpression or ArrowFunctionExpression:
                        Function((IFunction)assignment.Right, scope, (name, start, length));
                        return;
                    case ObjectExpression literal:
                        ObjectLiteral(literal, scope, name, start, length, name);
                        return;
                }

                Walk(assignment.Right, scope);
                return;
            }

            if (assignment.Left is Identifier or MemberExpression)
            {
                Walk(assignment.Left, scope);
            }
            else
            {
                Pattern(assignment.Left, scope);
            }

            Walk(assignment.Right, scope);
        }

        /// <summary>
        /// An object literal: a namespace (<c>Shop.OrderLines = { render: render }</c>) defines each key under its name; a
        /// named literal at the top of a script is an outline entry with its function-valued keys inside.
        /// </summary>
        private void ObjectLiteral(ObjectExpression literal, Scope scope, string? outlineName, int start, int length, string? globalPrefix)
        {
            bool entered = false;
            if (outlineName is not null && literal.Properties.Any(p => p is Property { Value: FunctionExpression or ArrowFunctionExpression } || globalPrefix is not null))
            {
                model.Outline.Add(new ScriptOutline(outlineName, CodeSymbolKind.Class, start, length, literal.End, _depth, outlineName));
                _depth++;
                entered = true;
            }

            foreach (Node property in literal.Properties)
            {
                if (property is not Property p)
                {
                    Walk(property, scope);
                    continue;
                }

                (string Name, int Start, int Item3) key = !p.Computed ? p.Key switch { Identifier i => (i.Name, i.Start, i.End - i.Start), StringLiteral s => (s.Value, s.Start + 1, s.End - s.Start - 2), _ => default } : default;
                if (key.Name is { Length: > 0 } && globalPrefix is not null)
                {
                    model.Globals.Add(new ScriptGlobal(key.Start, key.Item3, globalPrefix + "." + key.Name, IsDefinition: true));
                    if (p.Value is Identifier value && Resolve(value.Name, scope) is { } aliased)
                    {
                        model.Aliases.Add((aliased, globalPrefix + "." + key.Name));
                    }
                }

                if (p.Computed)
                {
                    Walk(p.Key, scope);
                }

                if (key.Name is { Length: > 0 } && p.Value is FunctionExpression or ArrowFunctionExpression && (entered || _depth == 0))
                {
                    Function((IFunction)p.Value, scope, (key.Name, key.Start, key.Item3));
                }
                else
                {
                    Walk(p.Value, scope);
                }
            }

            Fold(literal.Start, literal.End, "{…}", minimumLines: 3);
            if (entered)
            {
                _depth--;
            }
        }

        private void Call(CallExpression call, Scope scope)
        {
            // .bulkSelect(…): a method call that may be a jQuery plugin some script defines.
            if (call.Callee is MemberExpression { Computed: false, Property: Identifier plugin } && Dotted(call.Callee) is null)
            {
                model.Globals.Add(new ScriptGlobal(plugin.Start, plugin.End - plugin.Start, "$.fn." + plugin.Name, IsDefinition: false));
            }

            // require('./x')
            if (call.Callee is Identifier { Name: "require" } && call.Arguments.Count == 1 && call.Arguments[0] is StringLiteral spec)
            {
                model.Imports.Add(new ScriptImport(spec.Start + 1, Math.Max(0, spec.End - spec.Start - 2), spec.Value, []));
            }

            Walk(call.Callee, scope);
            foreach (Expression argument in call.Arguments)
            {
                Walk(argument, scope);
            }
        }

        private void Fold(int start, int end, string label, int minimumLines) =>
            model.Folds.Add((start, end, CodeFoldKind.Block, label, minimumLines));
    }
}
