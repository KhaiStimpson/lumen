using Lumen.ParseWorker;

namespace Lumen.Code.TypeScript;

/// <summary>
/// A parsed TypeScript or JSX file, as the parse worker answered: nodes in reading order, each parent before its
/// children, never nested past <see cref="ParseLimits.MaxDepth"/>.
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

    /// <summary>The worker's answer, or an <see cref="InvalidDataException"/> when it is no tree over this text.</summary>
    public static TypeScriptTree FromWire(string text, ReadOnlySpan<WireNode> wire, string[] kinds, string[] fields, bool hasErrors)
    {
        TypeScriptNode[] nodes = new TypeScriptNode[wire.Length];
        Stack<int> open = new();
        for (int i = 0; i < wire.Length; i++)
        {
            WireNode node = wire[i];
            int siblingEnd = 0;
            while (open.TryPeek(out int last) && nodes[last].After == i)
            {
                siblingEnd = nodes[open.Pop()].End;
            }

            // The root covers every node; each other node lies in the innermost one still open, after its last sibling (the
            // node closed last, if any closed here).
            bool fits = open.TryPeek(out int parent)
                ? node.Parent == parent && node.After <= nodes[parent].After && node.Start >= nodes[parent].Start && node.End <= nodes[parent].End
                : i == 0 && node.Parent == -1 && node.After == wire.Length && node.Start >= 0 && node.End <= text.Length;
            if (!fits || node.Start < siblingEnd || node.After <= i || node.End < node.Start || node.Kind >= kinds.Length || node.Field >= fields.Length || open.Count > ParseLimits.MaxDepth)
            {
                throw new InvalidDataException("The parse worker's answer is not a tree over the text it was given.");
            }

            nodes[i] = new TypeScriptNode(kinds[node.Kind], node.Field == 0 ? null : fields[node.Field], node.Start, node.End, node.Parent, node.After, node.Named != 0);
            open.Push(i);
        }

        return new TypeScriptTree(text, nodes, hasErrors);
    }
}
