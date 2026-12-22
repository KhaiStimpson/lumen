namespace Lumen.Code.TypeScript;

/// <summary>
/// A parsed TypeScript or JSX file, copied out of the native parser: nodes in reading order, each parent before its
/// children, never nested past <see cref="TypeScriptSource.MaxDepth"/>.
/// </summary>
internal sealed class TypeScriptTree(string text, IReadOnlyList<TypeScriptNode> nodes, bool hasErrors)
{
    public string Text { get; } = text;

    public IReadOnlyList<TypeScriptNode> Nodes { get; } = nodes;

    /// <summary>Some of the file isn't valid syntax. The rest is still read, but nothing may be proved from it.</summary>
    public bool HasErrors { get; } = hasErrors;

    public ReadOnlySpan<char> TextOf(int node) => Text.AsSpan(Nodes[node].Start, Nodes[node].End - Nodes[node].Start);

    /// <summary>The indexes of a node's direct children, punctuation included.</summary>
    public IEnumerable<int> Children(int node)
    {
        for (int child = node + 1; child < Nodes[node].After; child = Nodes[child].After)
        {
            yield return child;
        }
    }

    /// <summary>The first direct child that is <paramref name="field"/> to its parent, or null.</summary>
    public int? Child(int node, string field)
    {
        foreach (int child in Children(node))
        {
            if (Nodes[child].Field == field)
            {
                return child;
            }
        }

        return null;
    }
}
