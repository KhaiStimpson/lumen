using Lumen.Triage;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Lumen.Code.Triage;

/// <summary>Every declaration and identifier in the pull request's changed C# files, on both sides.</summary>
internal sealed class RenameIndex
{
    private readonly Dictionary<string, List<DeclarationKind>> _declarations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _baseIdentifiers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _headIdentifiers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _observedNames = new(StringComparer.Ordinal);

    private enum DeclarationKind
    {
        Local,
        PrivateMember,
        Type,
        Leaky,
    }

    public static RenameIndex For(HunkContext context) =>
        context.Workspace.GetOrAdd("rename-index", () => new RenameIndex(context));

    private RenameIndex(HunkContext context)
    {
        foreach (string path in context.Sources.Paths.Where(CSharpHunkProof.IsCSharp))
        {
            if (context.Sources.Base(path) is { } baseText &&
                context.Workspace.GetOrAdd("fingerprint:base:" + path, () => CodeFingerprint.Of(baseText)) is { } before)
            {
                _baseIdentifiers[path] = Identifiers(before);
                ObserveNames(before);
                foreach (SyntaxToken token in before.Root.DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken)))
                {
                    if (KindOf(token) is { } kind)
                    {
                        if (!_declarations.TryGetValue(token.ValueText, out List<DeclarationKind>? list))
                        {
                            _declarations[token.ValueText] = list = [];
                        }

                        list.Add(kind);
                    }
                }
            }

            if (context.Sources.Head(path) is { } headText &&
                context.Workspace.GetOrAdd("fingerprint:head:" + path, () => CodeFingerprint.Of(headText)) is { } after)
            {
                _headIdentifiers[path] = Identifiers(after);
                ObserveNames(after);
            }
        }
    }

    public bool IsSafeRename(string path, string from, string to)
    {
        if (_observedNames.Contains(from) || _observedNames.Contains(to) ||
            !_declarations.TryGetValue(from, out List<DeclarationKind>? kinds) || kinds.Any(k => k == DeclarationKind.Leaky))
        {
            return false;
        }

        if (!_headIdentifiers.TryGetValue(path, out HashSet<string>? head) || head.Contains(from) ||
            !_baseIdentifiers.TryGetValue(path, out HashSet<string>? @base) || @base.Contains(to))
        {
            return false;
        }

        // A type is visible everywhere: no changed file may still use the old name or already use the new one.
        return !kinds.Contains(DeclarationKind.Type) ||
               (!_headIdentifiers.Values.Any(ids => ids.Contains(from)) && !_baseIdentifiers.Values.Any(ids => ids.Contains(to)));
    }

    private static HashSet<string> Identifiers(CodeFingerprint fingerprint) =>
        fingerprint.Tokens.Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.ValueText).ToHashSet(StringComparer.Ordinal);

    private void ObserveNames(CodeFingerprint fingerprint)
    {
        // Token equality under a rename does not preserve nameof output or reflected type identity.
        foreach (SyntaxNode node in fingerprint.Root.DescendantNodes().Where(node =>
                     node is TypeOfExpressionSyntax ||
                     node is InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } }))
        {
            _observedNames.UnionWith(node.DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.ValueText));
        }

        // `new { total }` names its property after the variable, which serialisers and views read.
        foreach (AnonymousObjectMemberDeclaratorSyntax member in fingerprint.Root.DescendantNodes().OfType<AnonymousObjectMemberDeclaratorSyntax>().Where(m => m.NameEquals is null))
        {
            _observedNames.UnionWith(member.DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.ValueText));
        }

        ObserveEndpointParameters(fingerprint.Root);
    }

    /// <summary>A minimal API handler's parameter names are its query string and route keys.</summary>
    private void ObserveEndpointParameters(SyntaxNode root)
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
                        ObserveParameters(lambda.ParameterList);
                        break;
                    case SimpleLambdaExpressionSyntax lambda:
                        _observedNames.Add(lambda.Parameter.Identifier.ValueText);
                        break;
                    case AnonymousMethodExpressionSyntax { ParameterList: { } parameters }:
                        ObserveParameters(parameters);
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
                ObserveParameters(method.ParameterList);
            }
            else if (node is LocalFunctionStatementSyntax local && handlers.Contains(local.Identifier.ValueText))
            {
                ObserveParameters(local.ParameterList);
            }
        }
    }

    private void ObserveParameters(ParameterListSyntax parameters) =>
        _observedNames.UnionWith(parameters.Parameters.Select(p => p.Identifier.ValueText));

    /// <summary>The kind of declaration <paramref name="token"/> names, or null when it is a use, not a declaration.</summary>
    private static DeclarationKind? KindOf(SyntaxToken token) => token.Parent switch
    {
        VariableDeclaratorSyntax v when v.Identifier == token => v.Parent?.Parent switch
        {
            FieldDeclarationSyntax f => IsPrivate(f.Modifiers, f) ? DeclarationKind.PrivateMember : DeclarationKind.Leaky,
            EventFieldDeclarationSyntax e => IsPrivate(e.Modifiers, e) ? DeclarationKind.PrivateMember : DeclarationKind.Leaky,
            _ => DeclarationKind.Local,
        },
        SingleVariableDesignationSyntax => DeclarationKind.Local,
        ForEachStatementSyntax f when f.Identifier == token => DeclarationKind.Local,
        CatchDeclarationSyntax => DeclarationKind.Local,
        LocalFunctionStatementSyntax l when l.Identifier == token => DeclarationKind.Local,
        QueryClauseSyntax or QueryContinuationSyntax => DeclarationKind.Local,
        TypeParameterSyntax => DeclarationKind.Local,
        ParameterSyntax p when p.Identifier == token => p.Parent?.Parent switch
        {
            LambdaExpressionSyntax or AnonymousMethodExpressionSyntax or LocalFunctionStatementSyntax => DeclarationKind.Local,
            MethodDeclarationSyntax m => IsPrivate(m.Modifiers, m) && !m.Modifiers.Any(SyntaxKind.PartialKeyword) ? DeclarationKind.Local : DeclarationKind.Leaky,
            _ => DeclarationKind.Leaky,
        },
        MethodDeclarationSyntax m when m.Identifier == token =>
            IsPrivate(m.Modifiers, m) && !m.Modifiers.Any(SyntaxKind.PartialKeyword) ? DeclarationKind.PrivateMember : DeclarationKind.Leaky,
        PropertyDeclarationSyntax p when p.Identifier == token => IsPrivate(p.Modifiers, p) ? DeclarationKind.PrivateMember : DeclarationKind.Leaky,
        EventDeclarationSyntax e when e.Identifier == token => IsPrivate(e.Modifiers, e) ? DeclarationKind.PrivateMember : DeclarationKind.Leaky,
        EnumMemberDeclarationSyntax => DeclarationKind.Leaky,
        BaseTypeDeclarationSyntax t when t.Identifier == token => IsRoutedByName(token.ValueText) ? DeclarationKind.Leaky : DeclarationKind.Type,
        DelegateDeclarationSyntax d when d.Identifier == token => DeclarationKind.Type,
        ConstructorDeclarationSyntax or DestructorDeclarationSyntax => DeclarationKind.Type,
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
