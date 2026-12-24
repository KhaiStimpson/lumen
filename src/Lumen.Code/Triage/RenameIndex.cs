using Lumen.Triage;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Lumen.Code.Triage;

/// <summary>What the pull request's changed C# files declare and use, on both sides, as names.</summary>
internal sealed class RenameIndex
{
    private readonly Dictionary<string, DeclarationKinds> _declarations = new(StringComparer.Ordinal);
    private readonly HashSet<string> _baseIdentifiers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _headIdentifiers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _observedNames = new(StringComparer.Ordinal);

    [Flags]
    private enum DeclarationKinds
    {
        Local = 1,
        PrivateMember = 2,
        Type = 4,
        Leaky = 8,
    }

    public static RenameIndex For(HunkContext context) =>
        context.Workspace.GetOrAdd("rename-index", () => new RenameIndex(context));

    private RenameIndex(HunkContext context) => Parallel.ForEach(context.Sources.Paths.Where(CSharpHunkProof.IsCSharp), AnalysisThreads.Options(), path =>
    {
        if (context.Sources.Base(path) is { } baseText && CodeFingerprint.Of(baseText) is { } before)
        {
            HashSet<string> identifiers = before.Identifiers();
            HashSet<string> observed = ObservedNames(before.Root);
            List<(string Name, DeclarationKinds Kind)> declared = [.. before.Root.DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken))
                .Select(t => (t.ValueText, Kind: KindOf(t))).Where(t => t.Kind is not null).Select(t => (t.ValueText, t.Kind!.Value))];
            lock (_declarations)
            {
                _baseIdentifiers.UnionWith(identifiers);
                _observedNames.UnionWith(observed);
                foreach ((string name, DeclarationKinds kind) in declared)
                {
                    _declarations[name] = _declarations.GetValueOrDefault(name) | kind;
                }
            }
        }

        if (context.Sources.Head(path) is { } headText && CodeFingerprint.Of(headText) is { } after)
        {
            HashSet<string> identifiers = after.Identifiers();
            HashSet<string> observed = ObservedNames(after.Root);
            lock (_declarations)
            {
                _headIdentifiers.UnionWith(identifiers);
                _observedNames.UnionWith(observed);
            }
        }
    });

    public bool IsSafeRename(HunkContext context, string from, string to)
    {
        if (_observedNames.Contains(from) || _observedNames.Contains(to) ||
            !_declarations.TryGetValue(from, out DeclarationKinds kinds) || kinds.HasFlag(DeclarationKinds.Leaky))
        {
            return false;
        }

        if (CSharpHunkProof.Identifiers(context, isBase: false) is not { } head || head.Contains(from) ||
            CSharpHunkProof.Identifiers(context, isBase: true) is not { } @base || @base.Contains(to))
        {
            return false;
        }

        // A type is visible everywhere: no changed file may still use the old name or already use the new one.
        return !kinds.HasFlag(DeclarationKinds.Type) || (!_headIdentifiers.Contains(from) && !_baseIdentifiers.Contains(to));
    }

    /// <summary>Names that something reads as text, so a rename changes what the program does.</summary>
    private static HashSet<string> ObservedNames(SyntaxNode root)
    {
        // Token equality under a rename does not preserve nameof output or reflected type identity.
        HashSet<string> observed = new(StringComparer.Ordinal);
        foreach (SyntaxNode node in root.DescendantNodes().Where(node =>
                     node is TypeOfExpressionSyntax ||
                     node is InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } }))
        {
            observed.UnionWith(node.DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.ValueText));
        }

        // `new { total }` names its property after the variable, which serialisers and views read.
        foreach (AnonymousObjectMemberDeclaratorSyntax member in root.DescendantNodes().OfType<AnonymousObjectMemberDeclaratorSyntax>().Where(m => m.NameEquals is null))
        {
            observed.UnionWith(member.DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.ValueText));
        }

        ObserveEndpointParameters(root, observed);
        return observed;
    }

    /// <summary>A minimal API handler's parameter names are its query string and route keys.</summary>
    private static void ObserveEndpointParameters(SyntaxNode root, HashSet<string> observed)
    {
        HashSet<string> handlers = new(StringComparer.Ordinal);
        foreach (InvocationExpressionSyntax call in root.DescendantNodes().OfType<InvocationExpressionSyntax>()
                     .Where(c => c.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: { } name } && name.StartsWith("Map", StringComparison.Ordinal)))
        {
            foreach (ExpressionSyntax argument in call.ArgumentList.Arguments.Select(a => a.Expression))
            {
                switch (argument)
                {
                    case ParenthesizedLambdaExpressionSyntax lambda:
                        ObserveParameters(lambda.ParameterList, observed);
                        break;
                    case SimpleLambdaExpressionSyntax lambda:
                        observed.Add(lambda.Parameter.Identifier.ValueText);
                        break;
                    case AnonymousMethodExpressionSyntax { ParameterList: { } parameters }:
                        ObserveParameters(parameters, observed);
                        break;
                    case IdentifierNameSyntax handler:
                        handlers.Add(handler.Identifier.ValueText);
                        break;
                    case MemberAccessExpressionSyntax handler:
                        handlers.Add(handler.Name.Identifier.ValueText);
                        break;
                }
            }
        }

        foreach (SyntaxNode node in handlers.Count == 0 ? [] : root.DescendantNodes())
        {
            if (node is MethodDeclarationSyntax method && handlers.Contains(method.Identifier.ValueText))
            {
                ObserveParameters(method.ParameterList, observed);
            }
            else if (node is LocalFunctionStatementSyntax local && handlers.Contains(local.Identifier.ValueText))
            {
                ObserveParameters(local.ParameterList, observed);
            }
        }
    }

    private static void ObserveParameters(ParameterListSyntax parameters, HashSet<string> observed) =>
        observed.UnionWith(parameters.Parameters.Select(p => p.Identifier.ValueText));

    /// <summary>The kind of declaration <paramref name="token"/> names, or null when it is a use, not a declaration.</summary>
    private static DeclarationKinds? KindOf(SyntaxToken token) => token.Parent switch
    {
        VariableDeclaratorSyntax v when v.Identifier == token => v.Parent?.Parent switch
        {
            FieldDeclarationSyntax f => IsPrivate(f.Modifiers, f) ? DeclarationKinds.PrivateMember : DeclarationKinds.Leaky,
            EventFieldDeclarationSyntax e => IsPrivate(e.Modifiers, e) ? DeclarationKinds.PrivateMember : DeclarationKinds.Leaky,
            _ => DeclarationKinds.Local,
        },
        SingleVariableDesignationSyntax => DeclarationKinds.Local,
        ForEachStatementSyntax f when f.Identifier == token => DeclarationKinds.Local,
        CatchDeclarationSyntax => DeclarationKinds.Local,
        LocalFunctionStatementSyntax l when l.Identifier == token => DeclarationKinds.Local,
        QueryClauseSyntax or QueryContinuationSyntax => DeclarationKinds.Local,
        TypeParameterSyntax => DeclarationKinds.Local,
        ParameterSyntax p when p.Identifier == token => p.Parent?.Parent switch
        {
            LambdaExpressionSyntax or AnonymousMethodExpressionSyntax or LocalFunctionStatementSyntax => DeclarationKinds.Local,
            MethodDeclarationSyntax m => IsPrivate(m.Modifiers, m) && !m.Modifiers.Any(SyntaxKind.PartialKeyword) ? DeclarationKinds.Local : DeclarationKinds.Leaky,
            _ => DeclarationKinds.Leaky,
        },
        MethodDeclarationSyntax m when m.Identifier == token =>
            IsPrivate(m.Modifiers, m) && !m.Modifiers.Any(SyntaxKind.PartialKeyword) ? DeclarationKinds.PrivateMember : DeclarationKinds.Leaky,
        PropertyDeclarationSyntax p when p.Identifier == token => IsPrivate(p.Modifiers, p) ? DeclarationKinds.PrivateMember : DeclarationKinds.Leaky,
        EventDeclarationSyntax e when e.Identifier == token => IsPrivate(e.Modifiers, e) ? DeclarationKinds.PrivateMember : DeclarationKinds.Leaky,
        EnumMemberDeclarationSyntax => DeclarationKinds.Leaky,
        BaseTypeDeclarationSyntax t when t.Identifier == token => IsRoutedByName(token.ValueText) ? DeclarationKinds.Leaky : DeclarationKinds.Type,
        DelegateDeclarationSyntax d when d.Identifier == token => DeclarationKinds.Type,
        ConstructorDeclarationSyntax or DestructorDeclarationSyntax => DeclarationKinds.Type,
        _ => null,
    };

    private static bool IsPrivate(SyntaxTokenList modifiers, SyntaxNode member) =>
        member.Parent is not InterfaceDeclarationSyntax &&
        !modifiers.Any(SyntaxKind.PublicKeyword) &&
        !modifiers.Any(SyntaxKind.ProtectedKeyword) &&
        !modifiers.Any(SyntaxKind.InternalKeyword) &&
        !modifiers.Any(SyntaxKind.OverrideKeyword) &&
        !modifiers.Any(SyntaxKind.ExternKeyword) &&
        // An attribute can hand the name to a serialiser or a framework ([DataMember], [JsonInclude]).
        member is not MemberDeclarationSyntax { AttributeLists.Count: > 0 };

    /// <summary>ASP.NET Core takes routes and view folders from these type names.</summary>
    private static bool IsRoutedByName(string type) =>
        type.EndsWith("Controller", StringComparison.Ordinal) || type.EndsWith("ViewComponent", StringComparison.Ordinal);
}
