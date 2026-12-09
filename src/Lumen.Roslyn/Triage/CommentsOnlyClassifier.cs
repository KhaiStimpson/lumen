using Lumen.Analysis;
using Lumen.Domain;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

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
