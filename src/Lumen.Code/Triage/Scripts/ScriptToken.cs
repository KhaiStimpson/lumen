namespace Lumen.Code.Triage.Scripts;

/// <summary>
/// One step of a tree read in order: a word of the code, or the start or end of what words make together. Two files
/// with the same steps are the same tree.
/// </summary>
/// <param name="Text">The word; empty for the start or end of a node.</param>
/// <param name="Node">The node in its own file's tree. Not compared.</param>
/// <param name="HasLineBefore">A line break comes before it.</param>
/// <param name="IsLineFree">A line break here means nothing. Elsewhere it may end a statement, or make <c>async</c> a name.</param>
internal readonly record struct ScriptToken(string Kind, string Text, int Node, bool HasLineBefore, bool IsLineFree)
{
    /// <summary>An identifier, as a value or as a type: not a property's name.</summary>
    public bool IsName => Text.Length > 0 && Kind is "identifier" or "type_identifier";

    public bool HasSameLines(ScriptToken other) => HasLineBefore == other.HasLineBefore || (IsLineFree && other.IsLineFree);

    public static bool AreSame(ScriptToken a, ScriptToken b) =>
        a.Kind == b.Kind && string.Equals(a.Text, b.Text, StringComparison.Ordinal) && a.HasSameLines(b);

    public static bool AreSame(IReadOnlyList<ScriptToken> a, IReadOnlyList<ScriptToken> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Count; i++)
        {
            if (!AreSame(a[i], b[i]))
            {
                return false;
            }
        }

        return true;
    }
}
