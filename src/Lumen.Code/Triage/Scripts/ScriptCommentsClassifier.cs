using Lumen.Domain;
using Lumen.Triage;

namespace Lumen.Code.Triage.Scripts;

/// <summary>Proves a hunk of TypeScript only changes comments that are for people.</summary>
internal sealed class ScriptCommentsClassifier : IHunkClassifier
{
    public HunkVerdict? Classify(HunkContext context) =>
        ScriptHunkProof.For(context) is { SameTokens: true, SameComments: false }
            ? new(ChangeClass.CommentsOnly, FoldKind.Mechanical, ["comments only"])
            : null;
}
