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
        context.Workspace.GetOrAddForHunk(context, "proof", () => IsCSharp(context.File.Path) && Side(context, isBase: true) is { } before ? Of(before, context.BaseText!, context.Hunk) : null);

    /// <summary>One side of the hunk's file; null when it was not loaded or fails to parse.</summary>
    public static CodeFingerprint? Side(HunkContext context, bool isBase) =>
        context.Workspace.GetOrAddForFile(context, isBase ? "fingerprint:base" : "fingerprint:head", () => (isBase ? context.BaseText : context.HeadText) is { } text ? CodeFingerprint.Of(text) : null);

    /// <summary>The names in one side of the hunk's file; null as for <see cref="Side"/>.</summary>
    public static IReadOnlySet<string>? Identifiers(HunkContext context, bool isBase) =>
        context.Workspace.GetOrAddForFile(context, isBase ? "identifiers:base" : "identifiers:head", () => Side(context, isBase)?.Identifiers());

    /// <summary>As <see cref="For"/>, for a hunk of a file whose base is read already.</summary>
    public static CSharpHunkProof? Of(CodeFingerprint before, string baseText, DiffHunk hunk)
    {
        if (HunkApplier.ApplyToBase(baseText, hunk) is not { } applied || ChangesLineEndingInAToken(before, hunk))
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
