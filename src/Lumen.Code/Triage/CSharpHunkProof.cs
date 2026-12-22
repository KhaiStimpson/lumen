using Lumen.Domain;
using Lumen.Triage;

namespace Lumen.Code.Triage;

/// <summary>
/// The shared first step of every C# proof: the base file and the base file with only this hunk applied, both
/// fingerprinted. Judging one hunk at a time against the whole file means a changed line inside a string or a comment
/// is seen for what it is, which a hunk fragment on its own cannot show.
/// </summary>
public sealed record CSharpHunkProof(CodeFingerprint Before, CodeFingerprint After)
{
    public static bool IsCSharp(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    /// <summary>Null when the file is not C#, its base was not loaded, the hunk does not apply, or either side fails to parse.</summary>
    public static CSharpHunkProof? For(HunkContext context) =>
        context.Workspace.GetOrAdd(
            $"proof:{context.File.Path}:{context.Hunk.OldStart}:{context.Hunk.NewStart}",
            () => Create(context));

    private static CSharpHunkProof? Create(HunkContext context)
    {
        if (!IsCSharp(context.File.Path) || context.BaseText is not { } baseText)
        {
            return null;
        }

        CodeFingerprint? before = context.Workspace.GetOrAdd("fingerprint:base:" + context.File.Path, () => CodeFingerprint.Of(baseText));
        if (before is null || HunkApplier.ApplyToBase(baseText, context.Hunk) is not { } applied)
        {
            return null;
        }

        if (ChangesLineEndingInAToken(before, context.Hunk))
        {
            return null;
        }

        return CodeFingerprint.Of(applied) is { } after ? new CSharpHunkProof(before, after) : null;
    }

    /// <summary>
    /// A line replaced by the same text differs only in its line ending, which the parsed diff no longer holds. Inside
    /// a multi-line string that ending is part of the value.
    /// </summary>
    private static bool ChangesLineEndingInAToken(CodeFingerprint before, DiffHunk hunk)
    {
        HashSet<string> added = hunk.Lines.Where(l => l.Kind == DiffLineKind.Added).Select(l => l.Text.TrimEnd('\r')).ToHashSet(StringComparer.Ordinal);
        List<int> sameText = hunk.Lines.Where(l => l.Kind == DiffLineKind.Removed && added.Contains(l.Text.TrimEnd('\r'))).Select(l => l.OldNumber!.Value).ToList();
        return sameText.Count > 0 && before.LinesEndingInsideAToken.Overlaps(sameText);
    }

    public bool SameTokens => CodeFingerprint.SameTokens(Before.Tokens, After.Tokens);

    public bool SameComments => Before.Comments.SequenceEqual(After.Comments, StringComparer.Ordinal);

    /// <summary>The same directives around the same code. Only meaningful when both sides have as many tokens.</summary>
    public bool SameLayout => SameStructure && Before.StructureAt.SequenceEqual(After.StructureAt);

    public bool SameStructure => Before.Structure.SequenceEqual(After.Structure, StringComparer.Ordinal);
}
