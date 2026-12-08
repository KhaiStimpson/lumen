using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Lumen.Roslyn.Slicing;

/// <summary>A member declared in a type: its name and the 1-based head lines it spans.</summary>
public sealed record MemberInfo(string Name, string Kind, int StartLine, int EndLine)
{
    /// <summary>Declared <c>public</c>: a controller's public methods are its actions.</summary>
    public bool IsPublic { get; init; }

    /// <summary>
    /// Simple names in this member that can name a type (see <see cref="TypeInfo.Names"/>), and the type's own fields,
    /// properties and constructor parameters it uses (<c>_orders</c> in <c>_orders.Save()</c>).
    /// </summary>
    public IReadOnlySet<string> Names { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Attribute names on the member, without the "Attribute" suffix.</summary>
    public IReadOnlyList<string> Attributes { get; init; } = [];

    /// <summary>Types of parameters marked [FromServices] (handler injection).</summary>
    public IReadOnlyList<TypeRef> FromServices { get; init; } = [];

    /// <summary>Types constructed with <c>new</c> in this member.</summary>
    public IReadOnlySet<string> Constructed { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Member-access names (<c>x.Orders</c> gives "Orders"), for DbSet use.</summary>
    public IReadOnlySet<string> Accessed { get; init; } = new HashSet<string>(StringComparer.Ordinal);
}

/// <summary>A type as written in source: its simple name, any qualifier, and the type arguments' names.</summary>
public sealed record TypeRef(string Name, string? Qualifier, IReadOnlyList<TypeRef> Arguments)
{
    public override string ToString() => Arguments.Count == 0 ? Name : $"{Name}<{string.Join(", ", Arguments)}>";
}

/// <summary>A type declared in the repository.</summary>
public sealed record TypeInfo(string Name, string Namespace, string Path, string Kind, int StartLine, int EndLine)
{
    public string QualifiedName => Namespace.Length == 0 ? Name : $"{Namespace}.{Name}";

    /// <summary>The name without any enclosing types ("InputModel" for "EditModel.InputModel").</summary>
    public string SimpleName => Name[(Name.LastIndexOf('.') + 1)..];

    public IReadOnlyList<TypeRef> BaseTypes { get; init; } = [];

    public IReadOnlyList<string> Attributes { get; init; } = [];

    /// <summary>Raw attribute text, e.g. <c>HtmlTargetElement("currency-input")</c>.</summary>
    public IReadOnlyList<string> AttributeText { get; init; } = [];

    /// <summary>Constructor and primary-constructor parameter types: what the type has injected.</summary>
    public IReadOnlyList<TypeRef> Injected { get; init; } = [];

    public IReadOnlyList<MemberInfo> Members { get; init; } = [];

    /// <summary>DbSet&lt;T&gt; properties: property name → entity type name.</summary>
    public IReadOnlyDictionary<string, string> DbSets { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// Simple names in the type that can name a type (for "references"): every name written where a type stands, and
    /// names in expressions that start a member access or stand alone and are not one of the type's own members,
    /// locals or parameters. <c>Activity</c> in <c>Activity.Current</c> counts; <c>Notes</c> in <c>customer.Notes</c>,
    /// or a <c>Notes</c> property being assigned, does not.
    /// </summary>
    public IReadOnlySet<string> Names { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    public IReadOnlySet<string> Constructed { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    public IReadOnlySet<string> Accessed { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// The declared type of each field, property and constructor parameter, by name: how <c>_orders.Save()</c> in a
    /// handler is traced to <c>IOrderService</c>.
    /// </summary>
    public IReadOnlyDictionary<string, TypeRef> MemberTypes { get; init; } = new Dictionary<string, TypeRef>(StringComparer.Ordinal);

    public bool IsInterface => Kind == "interface";

    /// <summary>An MVC or API controller: its public methods are actions.</summary>
    public bool IsController => DerivesFrom("Controller") || DerivesFrom("ControllerBase") || Attributes.Contains("ApiController");

    public bool DerivesFrom(string simpleName) => BaseTypes.Any(b => b.Name == simpleName);
}

/// <summary>One C# file: namespace, usings, its types, string literals (script paths in tag helpers) and DI registrations.</summary>
public sealed record CSharpFile(string Path, string Namespace, IReadOnlyList<string> Usings, IReadOnlyList<TypeInfo> Types)
{
    public bool HasGlobalUsings { get; init; }

    public IReadOnlyList<string> GlobalUsings { get; init; } = [];

    /// <summary>String literals that look like script or page paths ("/js/x.js", "?handler=X").</summary>
    public IReadOnlyList<string> PathLiterals { get; init; } = [];

    /// <summary>Simple names used in top-level statements (Program.cs).</summary>
    public IReadOnlySet<string> TopLevelNames { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary><c>services.AddX&lt;TService, TImpl&gt;()</c>: service → implementation simple names, with the line.</summary>
    public IReadOnlyList<(string Service, string Implementation, int Line)> Registrations { get; init; } = [];

    /// <summary>
    /// String arguments of HTTP client calls (<c>client.GetAsync("/Orders/Edit/5")</c>): the pages an integration test
    /// requests. An interpolated string gives its text up to the first hole.
    /// </summary>
    public IReadOnlyList<string> RequestPaths { get; init; } = [];

    /// <summary>Minimal-API routes: <c>app.MapGet("/x", …)</c> patterns with their line.</summary>
    public IReadOnlyList<(string Route, int Line)> MinimalApis { get; init; } = [];
}

/// <summary>Syntax-only C# reading: no build or restore needed, so it works on any checkout.</summary>
public static class CSharpReader
{
    private static readonly CSharpParseOptions Options = new(LanguageVersion.Preview, DocumentationMode.None);

    public static CSharpFile Read(string path, string text)
    {
        var tree = CSharpSyntaxTree.ParseText(text, Options, path);
        var root = tree.GetCompilationUnitRoot();

        // Every query below reads this one walk of the tree instead of walking it again.
        var walk = new SyntaxWalk(root);
        var fileNamespace = root.Members.OfType<FileScopedNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString()
            ?? walk.Namespaces.FirstOrDefault()?.Name.ToString()
            ?? "";
        var usings = walk.Usings
            .Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None) && u.Name is not null)
            .Select(u => u.Name!.ToString())
            .ToList();

        // `using static A.B.C;` and `using X = A.B.C;` make namespace A.B's type visible too (and A.B.C, if it is a namespace).
        foreach (var other in walk.Usings.Where(u => u.Alias is not null || !u.StaticKeyword.IsKind(SyntaxKind.None)))
        {
            var target = other.NamespaceOrType.ToString();
            usings.Add(target);
            if (target.LastIndexOf('.') is > 0 and var dot)
            {
                usings.Add(target[..dot]);
            }
        }

        usings = [.. usings.Distinct(StringComparer.Ordinal)];
        var globals = root.Usings.Where(u => u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) && u.Name is not null).Select(u => u.Name!.ToString()).ToList();

        var types = new List<TypeInfo>();
        foreach (var type in walk.Types)
        {
            types.Add(ReadType(tree, walk, type, NamespaceOf(type) ?? fileNamespace));
        }

        foreach (var del in walk.Delegates)
        {
            var span = tree.GetLineSpan(del.Span);
            types.Add(new TypeInfo(del.Identifier.ValueText, NamespaceOf(del) ?? fileNamespace, path, "delegate", span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1));
        }

        var literals = root.DescendantTokens()
            .Where(t => t.IsKind(SyntaxKind.StringLiteralToken) || t.IsKind(SyntaxKind.InterpolatedStringTextToken))
            .Select(t => t.ValueText)
            .Where(LooksLikePath)
            .ToList();

        var topLevel = root.Members.OfType<GlobalStatementSyntax>().ToList();
        var topNames = topLevel.SelectMany(g => walk.Within(g, walk.SimpleNames)).Select(n => n.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);

        return new CSharpFile(path, fileNamespace, usings, types)
        {
            HasGlobalUsings = globals.Count > 0,
            GlobalUsings = globals,
            PathLiterals = literals,
            TopLevelNames = topNames,
            Registrations = Registrations(tree, walk),
            RequestPaths = RequestPaths(walk),
            MinimalApis = MinimalApis(tree, walk),
        };
    }

    private static bool LooksLikePath(string value) =>
        value.Length is > 3 and < 300
        && (value.Contains("<script", StringComparison.OrdinalIgnoreCase)
            || (!value.Contains(' ', StringComparison.Ordinal)
                && (value.EndsWith(".js", StringComparison.OrdinalIgnoreCase) || value.Contains("handler=", StringComparison.OrdinalIgnoreCase))));

    private static string? NamespaceOf(SyntaxNode node)
    {
        var parts = node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Select(n => n.Name.ToString()).Reverse().ToList();
        return parts.Count == 0 ? null : string.Join('.', parts);
    }

    private static TypeInfo ReadType(SyntaxTree tree, SyntaxWalk walk, BaseTypeDeclarationSyntax type, string ns)
    {
        var span = tree.GetLineSpan(type.Span);
        var kind = type switch
        {
            InterfaceDeclarationSyntax => "interface",
            EnumDeclarationSyntax => "enum",
            RecordDeclarationSyntax r => r.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) ? "struct" : "record",
            StructDeclarationSyntax => "struct",
            _ => "class",
        };
        var outer = type.Ancestors().OfType<BaseTypeDeclarationSyntax>().Select(t => t.Identifier.ValueText).Reverse().ToList();
        var name = type.Identifier.ValueText;
        var bases = type.BaseList?.Types.Select(b => Ref(b.Type)).ToList() ?? [];
        var attributes = type.AttributeLists.SelectMany(l => l.Attributes).ToList();

        var injected = new List<TypeRef>();
        var memberTypes = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        var members = new List<MemberInfo>();
        var dbSets = new Dictionary<string, string>(StringComparer.Ordinal);
        if (type is TypeDeclarationSyntax typed)
        {
            // A class's primary constructor is how it is injected; a record's is its data, not a dependency.
            if (typed is not RecordDeclarationSyntax)
            {
                injected.AddRange((typed.ParameterList?.Parameters ?? default).Where(p => p.Type is not null).Select(p => Ref(p.Type!)));
            }

            foreach (var parameter in (typed.ParameterList?.Parameters ?? default).Where(p => p.Type is not null))
            {
                memberTypes.TryAdd(parameter.Identifier.ValueText, Ref(parameter.Type!));
            }

            foreach (var member in typed.Members)
            {
                if (member is BaseTypeDeclarationSyntax)
                {
                    continue;
                }

                if (member is ConstructorDeclarationSyntax ctor)
                {
                    injected.AddRange(ctor.ParameterList.Parameters.Where(p => p.Type is not null).Select(p => Ref(p.Type!)));
                }

                switch (member)
                {
                    case FieldDeclarationSyntax field:
                        foreach (var variable in field.Declaration.Variables)
                        {
                            memberTypes.TryAdd(variable.Identifier.ValueText, Ref(field.Declaration.Type));
                        }

                        break;
                    case PropertyDeclarationSyntax property:
                        memberTypes.TryAdd(property.Identifier.ValueText, Ref(property.Type));
                        break;
                }

                if (member is PropertyDeclarationSyntax { Type: GenericNameSyntax { Identifier.ValueText: "DbSet", TypeArgumentList.Arguments: [var entity] } } set)
                {
                    dbSets[set.Identifier.ValueText] = Ref(entity).Name;
                }
            }
        }

        var declared = Declared(walk, type);
        if (type is TypeDeclarationSyntax withMembers)
        {
            members.AddRange(withMembers.Members.Where(m => m is not BaseTypeDeclarationSyntax).Select(m => ReadMember(tree, walk, m, declared, memberTypes)));
        }

        var allNames = TypeNames(walk, type, declared, null);
        allNames.Remove(name);
        return new TypeInfo(outer.Count == 0 ? name : string.Join('.', outer) + "." + name, ns, tree.FilePath, kind, span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1)
        {
            BaseTypes = bases,
            Attributes = [.. attributes.Select(a => TrimAttribute(a.Name.ToString()))],
            AttributeText = [.. attributes.Select(a => a.ToString())],
            Injected = injected,
            MemberTypes = memberTypes,
            Members = members,
            DbSets = dbSets,
            Names = allNames,
            Constructed = Constructed(walk, type),
            Accessed = Accessed(walk, type),
        };
    }

    /// <summary>Names the type declares for something that is not a type: members, parameters, locals, range and pattern variables.</summary>
    private static HashSet<string> Declared(SyntaxWalk walk, SyntaxNode type)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in walk.Within(type, walk.Declarations))
        {
            var token = DeclaredIdentifier(node);
            if (token.ValueText.Length > 0)
            {
                names.Add(token.ValueText);
            }
        }

        return names;
    }

    /// <summary>The identifier a node declares for something that is not a type; default when it declares none.</summary>
    internal static SyntaxToken DeclaredIdentifier(SyntaxNode node) => node switch
            {
                VariableDeclaratorSyntax v => v.Identifier,
                ParameterSyntax p => p.Identifier,
                SingleVariableDesignationSyntax d => d.Identifier,
                ForEachStatementSyntax f => f.Identifier,
                PropertyDeclarationSyntax p => p.Identifier,
                MethodDeclarationSyntax m => m.Identifier,
                LocalFunctionStatementSyntax l => l.Identifier,
                EventDeclarationSyntax e => e.Identifier,
                EnumMemberDeclarationSyntax e => e.Identifier,
                CatchDeclarationSyntax c => c.Identifier,
                FromClauseSyntax f => f.Identifier,
                LetClauseSyntax l => l.Identifier,
                JoinClauseSyntax j => j.Identifier,
                QueryContinuationSyntax q => q.Identifier,
                TypeParameterSyntax t => t.Identifier,
                _ => default,
            };

    /// <summary>
    /// The simple names in <paramref name="scope"/> that can name a type. With <paramref name="fields"/>, the type's
    /// own fields, properties and constructor parameters used there are kept too, so a handler's calls can be traced.
    /// </summary>
    private static HashSet<string> TypeNames(SyntaxWalk walk, SyntaxNode scope, HashSet<string> declared, Dictionary<string, TypeRef>? fields)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in walk.Within(scope, walk.SimpleNames))
        {
            var text = name.Identifier.ValueText;
            if (InTypePosition(name))
            {
                names.Add(text);
                continue;
            }

            // `x.Name` and `x?.Name` are members; `Name = …` in an initializer, `name:` and `Name =` in an anonymous
            // object or attribute are labels; an attribute's own name is not a type name as written.
            if ((name.Parent is MemberAccessExpressionSyntax access && access.Name == name)
                || name.Parent is MemberBindingExpressionSyntax or NameColonSyntax or NameEqualsSyntax or AttributeSyntax
                || (name.Parent is AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } assigned && assigned.Left == name))
            {
                continue;
            }

            if (!declared.Contains(text) || (fields?.ContainsKey(text) ?? false))
            {
                names.Add(text);
            }
        }

        return names;
    }

    /// <summary>Written where only a type can stand: a declaration's type, a type argument, a base, a cast, <c>typeof</c>, <c>is</c>/<c>as</c>, a pattern's type.</summary>
    private static bool InTypePosition(SimpleNameSyntax name)
    {
        for (SyntaxNode node = name; node.Parent is { } parent; node = parent)
        {
            switch (parent)
            {
                case QualifiedNameSyntax or AliasQualifiedNameSyntax or NullableTypeSyntax or ArrayTypeSyntax or PointerTypeSyntax or RefTypeSyntax or TupleElementSyntax or TupleTypeSyntax:
                    continue;
                case TypeArgumentListSyntax or BaseTypeSyntax or TypeOfExpressionSyntax or DefaultExpressionSyntax or SizeOfExpressionSyntax or TypePatternSyntax
                    or TypeConstraintSyntax or ExplicitInterfaceSpecifierSyntax or ArrayCreationExpressionSyntax or StackAllocArrayCreationExpressionSyntax:
                    return true;
                case VariableDeclarationSyntax v:
                    return v.Type == node;
                case ParameterSyntax p:
                    return p.Type == node;
                case ObjectCreationExpressionSyntax o:
                    return o.Type == node;
                case CastExpressionSyntax c:
                    return c.Type == node;
                case PropertyDeclarationSyntax p:
                    return p.Type == node;
                case MethodDeclarationSyntax m:
                    return m.ReturnType == node;
                case LocalFunctionStatementSyntax l:
                    return l.ReturnType == node;
                case IndexerDeclarationSyntax i:
                    return i.Type == node;
                case EventDeclarationSyntax e:
                    return e.Type == node;
                case DelegateDeclarationSyntax d:
                    return d.ReturnType == node;
                case OperatorDeclarationSyntax o:
                    return o.ReturnType == node;
                case ConversionOperatorDeclarationSyntax c:
                    return c.Type == node;
                case DeclarationPatternSyntax d:
                    return d.Type == node;
                case RecursivePatternSyntax r:
                    return r.Type == node;
                case DeclarationExpressionSyntax d:
                    return d.Type == node;
                case ForEachStatementSyntax f:
                    return f.Type == node;
                case CatchDeclarationSyntax c:
                    return c.Type == node;
                case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.IsExpression) || b.IsKind(SyntaxKind.AsExpression):
                    return b.Right == node;
                default:
                    return false;
            }
        }

        return false;
    }

    private static MemberInfo ReadMember(SyntaxTree tree, SyntaxWalk walk, MemberDeclarationSyntax member, HashSet<string> declared, Dictionary<string, TypeRef> fields)
    {
        var span = tree.GetLineSpan(member.Span);
        var name = member switch
        {
            MethodDeclarationSyntax m => m.Identifier.ValueText,
            PropertyDeclarationSyntax p => p.Identifier.ValueText,
            ConstructorDeclarationSyntax => ".ctor",
            FieldDeclarationSyntax f => string.Join(",", f.Declaration.Variables.Select(v => v.Identifier.ValueText)),
            EventDeclarationSyntax e => e.Identifier.ValueText,
            EventFieldDeclarationSyntax e => string.Join(",", e.Declaration.Variables.Select(v => v.Identifier.ValueText)),
            IndexerDeclarationSyntax => "this[]",
            OperatorDeclarationSyntax o => "op_" + o.OperatorToken.ValueText,
            EnumMemberDeclarationSyntax em => em.Identifier.ValueText,
            _ => member.Kind().ToString(),
        };
        var kind = member switch
        {
            MethodDeclarationSyntax => "method",
            PropertyDeclarationSyntax => "property",
            ConstructorDeclarationSyntax => "constructor",
            FieldDeclarationSyntax => "field",
            _ => "member",
        };
        var fromServices = member is MethodDeclarationSyntax method
            ? method.ParameterList.Parameters
                .Where(p => p.Type is not null && p.AttributeLists.SelectMany(l => l.Attributes).Any(a => TrimAttribute(a.Name.ToString()) == "FromServices"))
                .Select(p => Ref(p.Type!))
                .ToList()
            : [];
        return new MemberInfo(name, kind, span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1)
        {
            IsPublic = member.Modifiers.Any(m => m.IsKind(SyntaxKind.PublicKeyword)),
            Names = TypeNames(walk, member, declared, fields),
            Attributes = [.. member.AttributeLists.SelectMany(l => l.Attributes).Select(a => TrimAttribute(a.Name.ToString()))],
            FromServices = fromServices,
            Constructed = Constructed(walk, member),
            Accessed = Accessed(walk, member),
        };
    }

    /// <summary>Types constructed with <c>new T(...)</c>, and target-typed <c>new(...)</c> where the target type is written.</summary>
    private static HashSet<string> Constructed(SyntaxWalk walk, SyntaxNode node)
    {
        var names = walk.Within(node, walk.ObjectCreations).Select(o => Ref(o.Type).Name).ToHashSet(StringComparer.Ordinal);
        foreach (var implicitNew in walk.Within(node, walk.ImplicitCreations))
        {
            var target = implicitNew.Parent switch
            {
                ArrowExpressionClauseSyntax { Parent: MethodDeclarationSyntax m } => m.ReturnType,
                ArrowExpressionClauseSyntax { Parent: PropertyDeclarationSyntax p } => p.Type,
                EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax v } } => v.Type,
                EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax p } => p.Type,
                ReturnStatementSyntax r => r.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.ReturnType,
                _ => null,
            };
            if (target is not null && target is not IdentifierNameSyntax { IsVar: true })
            {
                names.Add(Ref(target).Name);
            }
        }

        return names;
    }

    private static HashSet<string> Accessed(SyntaxWalk walk, SyntaxNode node) =>
        walk.Within(node, walk.MemberAccesses).Select(m => m.Name.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);

    public static TypeRef Ref(TypeSyntax type) => type switch
    {
        NullableTypeSyntax n => Ref(n.ElementType),
        ArrayTypeSyntax a => Ref(a.ElementType),
        QualifiedNameSyntax q => Ref(q.Right) with { Qualifier = q.Left.ToString() },
        AliasQualifiedNameSyntax a => Ref(a.Name),
        GenericNameSyntax g => new TypeRef(g.Identifier.ValueText, null, [.. g.TypeArgumentList.Arguments.Select(Ref)]),
        SimpleNameSyntax s => new TypeRef(s.Identifier.ValueText, null, []),
        PredefinedTypeSyntax p => new TypeRef(p.Keyword.ValueText, null, []),
        _ => new TypeRef(type.ToString(), null, []),
    };

    private static string TrimAttribute(string name)
    {
        var simple = name.Split('.')[^1];
        return simple.EndsWith("Attribute", StringComparison.Ordinal) ? simple[..^"Attribute".Length] : simple;
    }

    /// <summary><c>AddScoped&lt;IOrderService, OrderService&gt;()</c> and <c>AddScoped&lt;OrderService&gt;()</c>.</summary>
    private static List<(string, string, int)> Registrations(SyntaxTree tree, SyntaxWalk walk)
    {
        var found = new List<(string, string, int)>();
        foreach (var call in walk.Invocations)
        {
            if (call.Expression is MemberAccessExpressionSyntax { Name: GenericNameSyntax g }
                && g.Identifier.ValueText is "AddScoped" or "AddTransient" or "AddSingleton" or "TryAddScoped" or "TryAddTransient" or "TryAddSingleton")
            {
                var args = g.TypeArgumentList.Arguments.Select(a => Ref(a).Name).ToList();
                var line = tree.GetLineSpan(g.Span).StartLinePosition.Line + 1;
                if (args.Count == 2)
                {
                    found.Add((args[0], args[1], line));
                }
                else if (args.Count == 1)
                {
                    found.Add((args[0], args[0], line));
                }
            }
        }

        return found;
    }

    /// <summary>The first string argument of <c>GetAsync</c>, <c>PostAsync</c>… and of <c>new HttpRequestMessage(method, "…")</c>, when it is a rooted path.</summary>
    private static List<string> RequestPaths(SyntaxWalk walk)
    {
        var found = new List<string>();
        void Take(ArgumentListSyntax? arguments)
        {
            foreach (var argument in arguments?.Arguments ?? default)
            {
                var text = argument.Expression switch
                {
                    LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression) => literal.Token.ValueText,
                    InterpolatedStringExpressionSyntax { Contents: [InterpolatedStringTextSyntax first, ..] } => first.TextToken.ValueText + "{}",
                    _ => null,
                };
                if (text is { Length: > 1 and < 300 } && text[0] == '/' && !text.StartsWith("//", StringComparison.Ordinal))
                {
                    found.Add(text);
                }
            }
        }

        foreach (var call in walk.Invocations)
        {
            if (call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name }
                && (name.StartsWith("Get", StringComparison.Ordinal) || name.StartsWith("Post", StringComparison.Ordinal) || name.StartsWith("Put", StringComparison.Ordinal)
                    || name.StartsWith("Delete", StringComparison.Ordinal) || name.StartsWith("Patch", StringComparison.Ordinal) || name.StartsWith("Send", StringComparison.Ordinal))
                && name.EndsWith("Async", StringComparison.Ordinal))
            {
                Take(call.ArgumentList);
            }
        }

        foreach (var created in walk.Creations)
        {
            if (created is ImplicitObjectCreationExpressionSyntax || created is ObjectCreationExpressionSyntax { Type: var type } && Ref(type).Name == "HttpRequestMessage")
            {
                if (created.ArgumentList?.Arguments.Count == 2)
                {
                    Take(created.ArgumentList);
                }
            }
        }

        return [.. found.Distinct(StringComparer.Ordinal)];
    }

    private static List<(string, int)> MinimalApis(SyntaxTree tree, SyntaxWalk walk) =>
    [
        .. walk.Invocations
            .Where(c => c.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "MapGet" or "MapPost" or "MapPut" or "MapDelete" or "MapPatch" or "MapMethods" })
            .Select(c => (c.ArgumentList.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax lit ? lit.Token.ValueText : "?",
                tree.GetLineSpan(c.Span).StartLinePosition.Line + 1)),
    ];
}

/// <summary>
/// One preorder walk of a file's syntax tree (the order <c>DescendantNodes</c> gives), with each node's subtree as a
/// range of the walk and the nodes the reader asks about listed by kind. "Every X under this node" is then a slice of a
/// list instead of another walk of the subtree, and the answers come out in the same order.
/// </summary>
internal sealed class SyntaxWalk
{
    private readonly Dictionary<SyntaxNode, (int Start, int End)> _ranges = new(ReferenceEqualityComparer.Instance);
    private int _next;

    public SyntaxWalk(SyntaxNode root)
    {
        // An explicit stack: a long chain of `+` or calls nests deeper than recursion safely goes.
        var stack = new Stack<(SyntaxNode Node, int Start, ChildSyntaxList.Enumerator Children)>();
        stack.Push((root, Visit(root), root.ChildNodesAndTokens().GetEnumerator()));
        while (stack.Count > 0)
        {
            var (node, start, children) = stack.Pop();
            var descended = false;
            while (children.MoveNext())
            {
                if (children.Current.AsNode() is { } child)
                {
                    stack.Push((node, start, children));
                    stack.Push((child, Visit(child), child.ChildNodesAndTokens().GetEnumerator()));
                    descended = true;
                    break;
                }
            }

            // Only members (types, methods, top-level statements…) are ever asked for their subtree.
            if (!descended && node is MemberDeclarationSyntax)
            {
                _ranges[node] = (start, _next);
            }
        }
    }

    public List<NamespaceDeclarationSyntax> Namespaces { get; } = [];

    public List<UsingDirectiveSyntax> Usings { get; } = [];

    public List<BaseTypeDeclarationSyntax> Types { get; } = [];

    public List<DelegateDeclarationSyntax> Delegates { get; } = [];

    public List<InvocationExpressionSyntax> Invocations { get; } = [];

    public List<BaseObjectCreationExpressionSyntax> Creations { get; } = [];

    public Ranked<SimpleNameSyntax> SimpleNames { get; } = new();

    public Ranked<ObjectCreationExpressionSyntax> ObjectCreations { get; } = new();

    public Ranked<ImplicitObjectCreationExpressionSyntax> ImplicitCreations { get; } = new();

    public Ranked<MemberAccessExpressionSyntax> MemberAccesses { get; } = new();

    /// <summary>Nodes that declare a name for something that is not a type (see <see cref="CSharpReader"/>'s Declared).</summary>
    public Ranked<SyntaxNode> Declarations { get; } = new();

    /// <summary>The nodes of <paramref name="list"/> under <paramref name="scope"/>, not counting the scope itself, in walk order.</summary>
    public IEnumerable<T> Within<T>(SyntaxNode scope, Ranked<T> list)
        where T : SyntaxNode
    {
        var (start, end) = _ranges[scope];
        for (var i = list.FirstAtOrAfter(start + 1); i < list.Count && list.Rank(i) < end; i++)
        {
            yield return list[i];
        }
    }

    private int Visit(SyntaxNode node)
    {
        var rank = _next++;
        switch (node)
        {
            case NamespaceDeclarationSyntax ns:
                Namespaces.Add(ns);
                break;
            case UsingDirectiveSyntax u:
                Usings.Add(u);
                break;
            case BaseTypeDeclarationSyntax t:
                Types.Add(t);
                break;
            case DelegateDeclarationSyntax d:
                Delegates.Add(d);
                break;
            case InvocationExpressionSyntax call:
                Invocations.Add(call);
                break;
            case SimpleNameSyntax name:
                SimpleNames.Add(rank, name);
                break;
            case MemberAccessExpressionSyntax access:
                MemberAccesses.Add(rank, access);
                break;
        }

        if (node is BaseObjectCreationExpressionSyntax created)
        {
            Creations.Add(created);
            if (created is ObjectCreationExpressionSyntax explicitNew)
            {
                ObjectCreations.Add(rank, explicitNew);
            }
            else if (created is ImplicitObjectCreationExpressionSyntax implicitNew)
            {
                ImplicitCreations.Add(rank, implicitNew);
            }
        }

        if (CSharpReader.DeclaredIdentifier(node).ValueText.Length > 0)
        {
            Declarations.Add(rank, node);
        }

        return rank;
    }

    /// <summary>Nodes of one kind with their place in the walk, in walk order.</summary>
    internal sealed class Ranked<T>
        where T : SyntaxNode
    {
        private readonly List<int> _ranks = [];
        private readonly List<T> _nodes = [];

        public int Count => _nodes.Count;

        public T this[int index] => _nodes[index];

        public int Rank(int index) => _ranks[index];

        public void Add(int rank, T node)
        {
            _ranks.Add(rank);
            _nodes.Add(node);
        }

        public int FirstAtOrAfter(int rank)
        {
            var found = _ranks.BinarySearch(rank);
            return found >= 0 ? found : ~found;
        }
    }
}
