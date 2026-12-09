using Lumen.Domain;
using Lumen.Triage;

namespace Lumen.Code.Triage;

/// <summary>Proves a hunk only moves whitespace and line breaks: tokens, comments and directives are all unchanged.</summary>
public sealed class FormattingClassifier : IHunkClassifier
{
    public HunkVerdict? Classify(HunkContext context) =>
        CSharpHunkProof.For(context) is { SameTokens: true, SameComments: true, SameStructure: true }
            ? new(ChangeClass.Formatting, FoldKind.Mechanical, ["formatting only"])
            : null;
}
