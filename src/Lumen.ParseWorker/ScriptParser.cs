using System.Runtime.InteropServices;

namespace Lumen.ParseWorker;

/// <summary>One grammar and its names, and parsing with it.</summary>
internal sealed unsafe class ScriptParser
{
    private const ushort ErrorSymbol = ushort.MaxValue;

    private readonly nint _language;

    public ScriptParser(nint language)
    {
        _language = language;

        // The error symbol lies outside the grammar's own; it goes last.
        Kinds = [.. Names(TreeSitterNative.LanguageSymbolCount(language), id => TreeSitterNative.LanguageSymbolName(language, id)), "ERROR"];

        // Field ids start at 1; 0 has no name and means none.
        Fields = Names(TreeSitterNative.LanguageFieldCount(language) + 1, id => TreeSitterNative.LanguageFieldName(language, id));
    }

    public string[] Kinds { get; }

    public string[] Fields { get; }

    /// <summary>The nodes, or null when the tree is nested or grows past <see cref="ParseLimits"/>.</summary>
    public List<WireNode>? Parse(ReadOnlySpan<char> text, out bool hasErrors)
    {
        hasErrors = false;
        nint parser = TreeSitterNative.ParserNew();
        nint tree = 0;
        try
        {
            if (!TreeSitterNative.ParserSetLanguage(parser, _language))
            {
                throw new InvalidOperationException("The grammar doesn't fit the packaged tree-sitter.");
            }

            fixed (char* chars = text)
            {
                char empty = '\0';
                tree = TreeSitterNative.ParserParse(parser, 0, chars is null ? &empty : chars, (uint)text.Length * sizeof(char), TreeSitterNative.Utf16LittleEndian);
            }

            return tree == 0 ? null : Copy(tree, out hasErrors);
        }
        finally
        {
            if (tree != 0)
            {
                TreeSitterNative.TreeDelete(tree);
            }

            TreeSitterNative.ParserDelete(parser);
        }
    }

    private List<WireNode>? Copy(nint tree, out bool hasErrors)
    {
        List<WireNode> nodes = [];
        Stack<int> open = new();
        TreeSitterNative.Node root = TreeSitterNative.TreeRootNode(tree);
        hasErrors = TreeSitterNative.NodeHasError(root);
        TreeSitterNative.TreeCursor cursor = TreeSitterNative.CursorNew(root);
        try
        {
            while (nodes.Count < ParseLimits.MaxNodes)
            {
                TreeSitterNative.Node node = TreeSitterNative.CursorCurrentNode(&cursor);
                ushort symbol = TreeSitterNative.NodeSymbol(node);
                int index = nodes.Count;
                nodes.Add(new WireNode(
                    (int)(TreeSitterNative.NodeStartByte(node) / sizeof(char)),
                    (int)(TreeSitterNative.NodeEndByte(node) / sizeof(char)),
                    open.TryPeek(out int parent) ? parent : -1,
                    index + 1,
                    symbol == ErrorSymbol ? (ushort)(Kinds.Length - 1) : symbol,
                    TreeSitterNative.CursorCurrentFieldId(&cursor),
                    TreeSitterNative.NodeIsNamed(node) ? 1 : 0));

                if (TreeSitterNative.CursorGotoFirstChild(&cursor))
                {
                    open.Push(index);
                    if (open.Count > ParseLimits.MaxDepth)
                    {
                        return null;
                    }

                    continue;
                }

                while (!TreeSitterNative.CursorGotoNextSibling(&cursor))
                {
                    if (!TreeSitterNative.CursorGotoParent(&cursor))
                    {
                        return nodes;
                    }

                    int closed = open.Pop();
                    nodes[closed] = nodes[closed] with { After = nodes.Count };
                }
            }

            return null;
        }
        finally
        {
            TreeSitterNative.CursorDelete(&cursor);
        }
    }

    private static string[] Names(uint count, Func<ushort, nint> name) =>
        [.. Enumerable.Range(0, (int)count).Select(id => Marshal.PtrToStringUTF8(name((ushort)id)) ?? "")];
}
