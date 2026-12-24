using System.Collections.Frozen;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Lumen.Code.Slicing;

/// <summary>Syntax-only C# reading: no build or restore needed, so it works on any checkout.</summary>
public static partial class CSharpReader
{
    private static readonly CSharpParseOptions Options = new(LanguageVersion.Preview, DocumentationMode.None);

    public static CSharpFile Read(string path, string text)
    {
        SyntaxTree tree = CSharpSource.Parse(text, Options, path);
        CompilationUnitSyntax root = tree.GetCompilationUnitRoot();

        // Every query below reads this one walk of the tree instead of walking it again.
        SyntaxWalk walk = new(root);
        string fileNamespace = root.Members.OfType<FileScopedNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString()
            ?? walk.Namespaces.FirstOrDefault()?.Name.ToString()
            ?? "";
        List<string> usings = walk.Usings
            .Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None) && u.Name is not null)
            .Select(u => u.Name!.ToString())
            .ToList();

        // `using static A.B.C;` and `using X = A.B.C;` make namespace A.B's type visible too (and A.B.C, if it is a namespace).
        foreach (UsingDirectiveSyntax other in walk.Usings.Where(u => u.Alias is not null || !u.StaticKeyword.IsKind(SyntaxKind.None)))
        {
            string target = other.NamespaceOrType.ToString();
            usings.Add(target);
            if (target.LastIndexOf('.') is > 0 and var dot)
            {
                usings.Add(target[..dot]);
            }
        }

        usings = [.. usings.Distinct(StringComparer.Ordinal)];
        List<string> globals = root.Usings.Where(u => u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) && u.Name is not null).Select(u => u.Name!.ToString()).ToList();

        List<MappedEndpoint> endpoints = Endpoints(tree, walk);
        List<TypeInfo> types = new();
        foreach (BaseTypeDeclarationSyntax type in walk.Types)
        {
            types.Add(ReadType(tree, walk, type, NamespaceOf(type) ?? fileNamespace, endpoints));
        }

        foreach (DelegateDeclarationSyntax del in walk.Delegates)
        {
            FileLinePositionSpan span = tree.GetLineSpan(del.Span);
            types.Add(new TypeInfo(del.Identifier.ValueText, NamespaceOf(del) ?? fileNamespace, path, "delegate", span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1));
        }

        List<string> literals = root.DescendantTokens()
            .Where(t => t.IsKind(SyntaxKind.StringLiteralToken) || t.IsKind(SyntaxKind.InterpolatedStringTextToken))
            .Select(t => t.ValueText)
            .Where(LooksLikePath)
            .ToList();

        return new CSharpFile(path, fileNamespace, Compact(usings), Compact(types))
        {
            GlobalUsings = Compact(globals),
            PathLiterals = Compact(literals),
            Registrations = Compact(Registrations(tree, walk)),
            RequestPaths = Compact(RequestPaths(walk)),
            MinimalApis = Compact(MinimalApis(tree, walk)),
            Endpoints = Compact(endpoints),
            GroupCalls = Compact(GroupCalls(walk)),
        };
    }

    /// <summary>A model outlives its parse and there is one per file, type and member: no spare capacity, and empty ones are shared.</summary>
    private static T[] Compact<T>(IEnumerable<T> items) => [.. items];

    private static IReadOnlySet<string> Compact(HashSet<string> names)
    {
        if (names.Count == 0)
        {
            return FrozenSet<string>.Empty;
        }

        names.TrimExcess();
        return names;
    }

    private static bool LooksLikePath(string value) =>
        value.Length is > 3 and < 300
        && (value.Contains("<script", StringComparison.OrdinalIgnoreCase)
            || (!value.Contains(' ', StringComparison.Ordinal)
                && (value.EndsWith(".js", StringComparison.OrdinalIgnoreCase) || value.Contains("handler=", StringComparison.OrdinalIgnoreCase))));

    private static string? NamespaceOf(SyntaxNode node)
    {
        List<string> parts = node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Select(n => n.Name.ToString()).Reverse().ToList();
        return parts.Count == 0 ? null : string.Join('.', parts);
    }

    private static TypeInfo ReadType(SyntaxTree tree, SyntaxWalk walk, BaseTypeDeclarationSyntax type, string ns, List<MappedEndpoint> endpoints)
    {
        FileLinePositionSpan span = tree.GetLineSpan(type.Span);
        string kind = type switch
        {
            InterfaceDeclarationSyntax => "interface",
            EnumDeclarationSyntax => "enum",
            RecordDeclarationSyntax r => r.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) ? "struct" : "record",
            StructDeclarationSyntax => "struct",
            _ => "class",
        };
        List<string> outer = type.Ancestors().OfType<BaseTypeDeclarationSyntax>().Select(t => t.Identifier.ValueText).Reverse().ToList();
        string name = type.Identifier.ValueText;
        List<TypeRef> bases = type.BaseList?.Types.Select(b => Ref(b.Type)).ToList() ?? [];
        List<AttributeSyntax> attributes = type.AttributeLists.SelectMany(l => l.Attributes).ToList();

        List<TypeRef> injected = new();
        Dictionary<string, TypeRef> memberTypes = new(StringComparer.Ordinal);
        Dictionary<string, string> dbSets = new(StringComparer.Ordinal);
        if (type is TypeDeclarationSyntax typed)
        {
            // A class's primary constructor is how it is injected; a record's is its data, not a dependency.
            if (typed is not RecordDeclarationSyntax)
            {
                injected.AddRange((typed.ParameterList?.Parameters ?? default).Where(p => p.Type is not null).Select(p => Ref(p.Type!)));
            }

            foreach (ParameterSyntax parameter in (typed.ParameterList?.Parameters ?? default).Where(p => p.Type is not null))
            {
                memberTypes.TryAdd(parameter.Identifier.ValueText, Ref(parameter.Type!));
            }

            foreach (MemberDeclarationSyntax member in typed.Members)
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
                        foreach (VariableDeclaratorSyntax variable in field.Declaration.Variables)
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

        HashSet<string> declared = Declared(walk, type);
        HashSet<string> allNames = TypeNames(walk, type, declared, null);
        allNames.Remove(name);
        TypeInfo info = new(outer.Count == 0 ? name : string.Join('.', outer) + "." + name, ns, tree.FilePath, kind, span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1)
        {
            BaseTypes = Compact(bases),
            Attributes = Compact(attributes.Select(a => TrimAttribute(a.Name.ToString()))),
            AttributeText = Compact(attributes.Select(a => a.ToString())),
            Injected = Compact(injected),
            DbSets = dbSets.Count == 0 ? FrozenDictionary<string, string>.Empty : dbSets,
            Names = Compact(allNames),
            Constructed = Compact(Constructed(walk, type)),
            Accessed = Compact(Accessed(walk, type)),
            Routes = Compact(Routes(type.AttributeLists)),
        };
        if (type is not TypeDeclarationSyntax withMembers)
        {
            return info;
        }

        // Only a member that a request can enter through is linked by what its body names: the others are most of a
        // repository's members, and their names are already in the type's.
        bool entered = false;
        List<MemberInfo> members = [];
        foreach (MemberDeclarationSyntax declaration in withMembers.Members.Where(m => m is not BaseTypeDeclarationSyntax))
        {
            MemberInfo member = ReadMember(tree, declaration);
            if (LinkResolver.IsEntryMember(info, member) || endpoints.Any(e => e.Type == name && e.Names.Contains(member.Name)))
            {
                entered = true;
                member = member with
                {
                    Names = Compact(TypeNames(walk, declaration, declared, memberTypes)),
                    Accessed = Compact(Accessed(walk, declaration)),
                };
            }

            members.Add(member);
        }

        return info with { Members = Compact(members), MemberTypes = entered ? memberTypes : FrozenDictionary<string, TypeRef>.Empty };
    }

    /// <summary>Names the type declares for something that is not a type: members, parameters, locals, range and pattern variables.</summary>
    private static HashSet<string> Declared(SyntaxWalk walk, SyntaxNode type)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (SyntaxNode node in walk.Within(type, walk.Declarations))
        {
            SyntaxToken token = DeclaredIdentifier(node);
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
    private static HashSet<string> TypeNames(SyntaxWalk walk, SyntaxNode scope, HashSet<string> declared, Dictionary<string, TypeRef>? fields) =>
        TypeNames(walk.Within(scope, walk.SimpleNames), declared, fields);

    private static HashSet<string> TypeNames(IEnumerable<SimpleNameSyntax> written, HashSet<string> declared, Dictionary<string, TypeRef>? fields)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (SimpleNameSyntax name in written)
        {
            string text = name.Identifier.ValueText;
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

    private static MemberInfo ReadMember(SyntaxTree tree, MemberDeclarationSyntax member)
    {
        FileLinePositionSpan span = tree.GetLineSpan(member.Span);
        string name = member switch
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
        string kind = member switch
        {
            MethodDeclarationSyntax => "method",
            PropertyDeclarationSyntax => "property",
            ConstructorDeclarationSyntax => "constructor",
            FieldDeclarationSyntax => "field",
            _ => "member",
        };
        List<TypeRef> fromServices = member is MethodDeclarationSyntax method
            ? method.ParameterList.Parameters
                .Where(p => p.Type is not null && p.AttributeLists.SelectMany(l => l.Attributes).Any(a => TrimAttribute(a.Name.ToString()) == "FromServices"))
                .Select(p => Ref(p.Type!))
                .ToList()
            : [];
        return new MemberInfo(name, kind, span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1)
        {
            IsPublic = member.Modifiers.Any(m => m.IsKind(SyntaxKind.PublicKeyword)),
            Attributes = Compact(member.AttributeLists.SelectMany(l => l.Attributes).Select(a => TrimAttribute(a.Name.ToString()))),
            FromServices = Compact(fromServices),
            Routes = Compact(Routes(member.AttributeLists)),
        };
    }

    /// <summary>Types constructed with <c>new T(...)</c>, and target-typed <c>new(...)</c> where the target type is written.</summary>
    private static HashSet<string> Constructed(SyntaxWalk walk, SyntaxNode node)
    {
        HashSet<string> names = walk.Within(node, walk.ObjectCreations).Select(o => Ref(o.Type).Name).ToHashSet(StringComparer.Ordinal);
        foreach (ImplicitObjectCreationExpressionSyntax implicitNew in walk.Within(node, walk.ImplicitCreations))
        {
            TypeSyntax? target = implicitNew.Parent switch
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
        string simple = name.Split('.')[^1];
        return simple.EndsWith("Attribute", StringComparison.Ordinal) ? simple[..^"Attribute".Length] : simple;
    }

    /// <summary><c>AddScoped&lt;IOrderService, OrderService&gt;()</c> and <c>AddScoped&lt;OrderService&gt;()</c>.</summary>
    private static List<(string, string, int)> Registrations(SyntaxTree tree, SyntaxWalk walk)
    {
        List<(string, string, int)> found = new();
        foreach (InvocationExpressionSyntax call in walk.Invocations)
        {
            if (call.Expression is MemberAccessExpressionSyntax { Name: GenericNameSyntax g }
                && g.Identifier.ValueText is "AddScoped" or "AddTransient" or "AddSingleton" or "TryAddScoped" or "TryAddTransient" or "TryAddSingleton")
            {
                List<string> args = g.TypeArgumentList.Arguments.Select(a => Ref(a).Name).ToList();
                int line = tree.GetLineSpan(g.Span).StartLinePosition.Line + 1;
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
        List<string> found = new();
        void Take(ArgumentListSyntax? arguments)
        {
            foreach (ArgumentSyntax argument in arguments?.Arguments ?? default)
            {
                string? text = argument.Expression switch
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

        foreach (InvocationExpressionSyntax call in walk.Invocations)
        {
            if (call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name }
                && (name.StartsWith("Get", StringComparison.Ordinal) || name.StartsWith("Post", StringComparison.Ordinal) || name.StartsWith("Put", StringComparison.Ordinal)
                    || name.StartsWith("Delete", StringComparison.Ordinal) || name.StartsWith("Patch", StringComparison.Ordinal) || name.StartsWith("Send", StringComparison.Ordinal))
                && name.EndsWith("Async", StringComparison.Ordinal))
            {
                Take(call.ArgumentList);
            }
        }

        foreach (BaseObjectCreationExpressionSyntax created in walk.Creations)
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
