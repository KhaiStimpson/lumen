using Lumen.Analysis;
using Lumen.Domain;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Lumen.Roslyn.Triage;

/// <summary>Proves a hunk only changes comments or doc comments: tokens and directives are unchanged.</summary>
public sealed class CommentsOnlyClassifier : IHunkClassifier
{
    public HunkVerdict? Classify(HunkContext context)
    {
        if (CSharpHunkProof.For(context) is not { SameTokens: true, SameStructure: true, SameComments: false } proof)
        {
            return null;
        }

        bool docs = proof.After.Root.DescendantTrivia().Any(IsDoc) || proof.Before.Root.DescendantTrivia().Any(IsDoc);
        return new(ChangeClass.CommentsOnly, FoldKind.Mechanical, [docs ? "comments and doc comments only" : "comments only"]);
    }

    private static bool IsDoc(SyntaxTrivia t) =>
        t.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) || t.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia);
}

/// <summary>
/// Proves a hunk only adds, removes or reorders plain <c>using Namespace;</c> directives. Aliases, <c>using static</c>
/// and <c>global using</c> are not plain: they change what a name binds to, so a change to one is never imports-only.
/// Adding or removing a plain import can also change name or extension-method resolution; only reordering is Skip.
/// </summary>
public sealed class ImportsOnlyClassifier : IHunkClassifier
{
    public HunkVerdict? Classify(HunkContext context)
    {
        if (CSharpHunkProof.For(context) is not { SameTokens: false, SameStructure: true, SameComments: true } proof)
        {
            return null;
        }

        (List<SyntaxToken> Code, List<string> Imports) before = Split(proof.Before.Root);
        (List<SyntaxToken> Code, List<string> Imports) after = Split(proof.After.Root);
        if (!CodeFingerprint.SameTokens(before.Code, after.Code))
        {
            return null;
        }

        List<string> added = after.Imports.Except(before.Imports, StringComparer.Ordinal).ToList();
        List<string> removed = before.Imports.Except(after.Imports, StringComparer.Ordinal).ToList();
        string reason = (added.Count, removed.Count) switch
        {
            (0, 0) => "usings reordered",
            (_, 0) => "usings added: " + string.Join(", ", added),
            (0, _) => "usings removed: " + string.Join(", ", removed),
            _ => $"usings changed: +{string.Join(", ", added)} −{string.Join(", ", removed)}",
        };
        return added.Count == 0 && removed.Count == 0
            ? new(ChangeClass.ImportsOnly, FoldKind.Mechanical, [reason])
            : new(ChangeClass.ImportsOnly, FoldKind.Open, [reason, "name binding may change"]);
    }

    private static (List<SyntaxToken> Code, List<string> Imports) Split(SyntaxNode root)
    {
        List<SyntaxToken> rest = new List<SyntaxToken>();
        List<string> imports = new List<string>();
        foreach (SyntaxToken token in root.DescendantTokens().Where(t => !t.IsKind(SyntaxKind.EndOfFileToken)))
        {
            if (token.Parent?.FirstAncestorOrSelf<UsingDirectiveSyntax>() is { } directive && IsPlain(directive))
            {
                if (token == directive.SemicolonToken)
                {
                    imports.Add(directive.NamespaceOrType.ToString());
                }

                continue;
            }

            rest.Add(token);
        }

        return (rest, imports);
    }

    private static bool IsPlain(UsingDirectiveSyntax d) =>
        d.Alias is null && d.StaticKeyword.IsKind(SyntaxKind.None) && d.GlobalKeyword.IsKind(SyntaxKind.None) &&
        d.UnsafeKeyword.IsKind(SyntaxKind.None);
}
