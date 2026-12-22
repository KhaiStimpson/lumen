using Lumen.Domain;
using Lumen.Triage;

namespace Lumen.Code.Triage.Scripts;

/// <summary>Proves a hunk of TypeScript leaves the same program and the same comments: a formatter's work.</summary>
internal sealed class ScriptFormattingClassifier : IHunkClassifier
{
    public HunkVerdict? Classify(HunkContext context) =>
        ScriptHunkProof.For(context) is { SameTokens: true, SameComments: true }
            ? new(ChangeClass.Formatting, FoldKind.Mechanical, ["formatting only"])
            : null;
}
