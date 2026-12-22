using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Lumen.Code.TypeScript;

/// <summary>
/// Every TypeScript, TSX and JSX parse of pull-request text goes through here. The parser (tree-sitter) is native code
/// in the engine's process, so what it is given and how long it runs are bounded, its tree is copied into managed memory
/// and freed before anything reads it, and a file past a bound is not read at all: null, which means no facts.
/// </summary>
internal static unsafe class TypeScriptSource
{
    public const int MaxChars = 1_000_000;

    /// <summary>Real code nests in the tens; anything reading the tree may recurse this deep.</summary>
    public const int MaxDepth = 500;

    /// <summary>
    /// Real code takes milliseconds, and a full-size file under two seconds. Recovering from errors can take minutes: a
    /// hundred thousand quote marks do.
    /// </summary>
    private static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(3);

    private static readonly Lazy<Grammar> TypeScript = new(() => new Grammar(TreeSitterNative.TypeScriptLanguage()));

    private static readonly Lazy<Grammar> Tsx = new(() => new Grammar(TreeSitterNative.TsxLanguage()));

    public static bool IsTypeScript(string path) => GrammarFor(path) is not null;

    /// <summary>The file's tree, or null when it isn't TypeScript or JSX, or is past a bound.</summary>
    public static TypeScriptTree? Parse(string path, string text, CancellationToken cancellationToken = default) =>
        Parse(path, text, MaxTime, cancellationToken);

    /// <summary>With a limit of the caller's own, so a test needn't wait for the real one.</summary>
    internal static TypeScriptTree? Parse(string path, string text, TimeSpan limit, CancellationToken cancellationToken)
    {
        if (GrammarFor(path) is not { } grammar || text.Length > MaxChars)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        nint parser = TreeSitterNative.ParserNew();
        nint tree = 0;
        try
        {
            if (parser == 0 || !TreeSitterNative.ParserSetLanguage(parser, grammar.Value.Language))
            {
                throw new InvalidOperationException("The TypeScript grammar doesn't fit the packaged tree-sitter.");
            }

            tree = ParseText(parser, text, limit, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return tree == 0 ? null : Copy(tree, grammar.Value, text);
        }
        finally
        {
            if (tree != 0)
            {
                TreeSitterNative.TreeDelete(tree);
            }

            if (parser != 0)
            {
                TreeSitterNative.ParserDelete(parser);
            }
        }
    }

    // The two grammars differ where "<T>x" is a cast in one and an element in the other. JSX files read as TSX.
    private static Lazy<Grammar>? GrammarFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".ts" or ".mts" or ".cts" => TypeScript,
        ".tsx" or ".jsx" => Tsx,
        _ => null,
    };

    private static nint ParseText(nint parser, string text, TimeSpan limit, CancellationToken cancellationToken)
    {
        fixed (char* chars = text)
        {
            Run run = new()
            {
                Text = (byte*)chars,
                Bytes = (uint)text.Length * sizeof(char),
                Started = Stopwatch.GetTimestamp(),
                Limit = limit,
                Cancellation = cancellationToken,
            };
#pragma warning disable CS8500 // The run stays on this stack frame, and only managed callbacks read it.
            void* payload = &run;
#pragma warning restore CS8500
            TreeSitterNative.Input input = new() { Payload = payload, Read = &Read, Encoding = TreeSitterNative.Utf16LittleEndian };
            TreeSitterNative.ParseOptions options = new() { Payload = payload, Progress = &Progress };
            return TreeSitterNative.ParserParse(parser, 0, input, options);
        }
    }

    // Exceptions must not leave these two: they are called from native code.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte* Read(void* payload, uint byteIndex, TreeSitterNative.Point position, uint* bytesRead)
    {
#pragma warning disable CS8500
        Run* run = (Run*)payload;
#pragma warning restore CS8500
        uint at = Math.Min(byteIndex, run->Bytes);
        *bytesRead = run->Bytes - at;
        return run->Text + at;
    }

    /// <summary>Non-zero stops the parse, which then returns no tree.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte Progress(TreeSitterNative.ParseState* state)
    {
#pragma warning disable CS8500
        Run* run = (Run*)state->Payload;
#pragma warning restore CS8500
        bool stop = run->Cancellation.IsCancellationRequested || Stopwatch.GetElapsedTime(run->Started) > run->Limit;
        return stop ? (byte)1 : (byte)0;
    }

    private static TypeScriptTree? Copy(nint tree, Grammar grammar, string text)
    {
        List<TypeScriptNode> nodes = [];
        Stack<int> open = new();
        TreeSitterNative.Node root = TreeSitterNative.TreeRootNode(tree);
        bool hasErrors = TreeSitterNative.NodeHasError(root);
        TreeSitterNative.TreeCursor cursor = TreeSitterNative.CursorNew(root);
        try
        {
            while (true)
            {
                TreeSitterNative.Node node = TreeSitterNative.CursorCurrentNode(&cursor);
                int index = nodes.Count;
                nodes.Add(new TypeScriptNode(
                    grammar.Kind(TreeSitterNative.NodeSymbol(node)),
                    grammar.Field(TreeSitterNative.CursorCurrentFieldId(&cursor)),
                    (int)(TreeSitterNative.NodeStartByte(node) / sizeof(char)),
                    (int)(TreeSitterNative.NodeEndByte(node) / sizeof(char)),
                    open.TryPeek(out int parent) ? parent : -1,
                    index + 1,
                    TreeSitterNative.NodeIsNamed(node)));

                if (TreeSitterNative.CursorGotoFirstChild(&cursor))
                {
                    open.Push(index);
                    if (open.Count > MaxDepth)
                    {
                        return null;
                    }

                    continue;
                }

                while (!TreeSitterNative.CursorGotoNextSibling(&cursor))
                {
                    if (!TreeSitterNative.CursorGotoParent(&cursor))
                    {
                        return new TypeScriptTree(text, nodes, hasErrors);
                    }

                    int closed = open.Pop();
                    nodes[closed] = nodes[closed] with { After = nodes.Count };
                }
            }
        }
        finally
        {
            TreeSitterNative.CursorDelete(&cursor);
        }
    }

    private struct Run
    {
        public byte* Text;
        public uint Bytes;
        public long Started;
        public TimeSpan Limit;
        public CancellationToken Cancellation;
    }

    /// <summary>A grammar and its names, read once: nodes then share one string per kind.</summary>
    private sealed class Grammar(nint language)
    {
        private readonly string[] _kinds = Names(TreeSitterNative.LanguageSymbolCount(language), id => TreeSitterNative.LanguageSymbolName(language, id));

        // Field ids start at 1; 0 means none.
        private readonly string[] _fields = Names(TreeSitterNative.LanguageFieldCount(language) + 1, id => TreeSitterNative.LanguageFieldName(language, id));

        public nint Language { get; } = language;

        public string Kind(ushort symbol) => symbol < _kinds.Length ? _kinds[symbol] : "ERROR";

        public string? Field(ushort id) => id == 0 || id >= _fields.Length ? null : _fields[id];

        private static string[] Names(uint count, Func<ushort, nint> name) =>
            [.. Enumerable.Range(0, (int)count).Select(id => Marshal.PtrToStringUTF8(name((ushort)id)) ?? "")];
    }
}
