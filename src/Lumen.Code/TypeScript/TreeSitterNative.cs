using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// The assembly's only native libraries: never looked for on the PATH or in the working directory.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]

namespace Lumen.Code.TypeScript;

/// <summary>
/// The part of tree-sitter's C API (<c>tree_sitter/api.h</c>, 0.26) that <see cref="TypeScriptSource"/> uses.
/// Struct layouts must match the header of the packaged version.
/// </summary>
internal static unsafe partial class TreeSitterNative
{
    private const string Core = "tree-sitter";

    public const int Utf16LittleEndian = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public uint Row;
        public uint Column;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Input
    {
        public void* Payload;
        public delegate* unmanaged[Cdecl]<void*, uint, Point, uint*, byte*> Read;
        public int Encoding;
        public void* Decode;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ParseState
    {
        public void* Payload;
        public uint CurrentByteOffset;
        public byte HasError;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ParseOptions
    {
        public void* Payload;
        public delegate* unmanaged[Cdecl]<ParseState*, byte> Progress;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Node
    {
        public fixed uint Context[4];
        public void* Id;
        public void* Tree;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TreeCursor
    {
        public void* Tree;
        public void* Id;
        public fixed uint Context[3];
    }

    [LibraryImport("tree-sitter-typescript", EntryPoint = "tree_sitter_typescript")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint TypeScriptLanguage();

    [LibraryImport("tree-sitter-tsx", EntryPoint = "tree_sitter_tsx")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint TsxLanguage();

    [LibraryImport(Core, EntryPoint = "ts_language_symbol_count")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint LanguageSymbolCount(nint language);

    [LibraryImport(Core, EntryPoint = "ts_language_symbol_name")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint LanguageSymbolName(nint language, ushort symbol);

    [LibraryImport(Core, EntryPoint = "ts_language_field_count")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint LanguageFieldCount(nint language);

    [LibraryImport(Core, EntryPoint = "ts_language_field_name_for_id")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint LanguageFieldName(nint language, ushort field);

    [LibraryImport(Core, EntryPoint = "ts_parser_new")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint ParserNew();

    [LibraryImport(Core, EntryPoint = "ts_parser_delete")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void ParserDelete(nint parser);

    [LibraryImport(Core, EntryPoint = "ts_parser_set_language")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ParserSetLanguage(nint parser, nint language);

    [LibraryImport(Core, EntryPoint = "ts_parser_parse_with_options")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint ParserParse(nint parser, nint oldTree, Input input, ParseOptions options);

    [LibraryImport(Core, EntryPoint = "ts_tree_delete")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void TreeDelete(nint tree);

    [LibraryImport(Core, EntryPoint = "ts_tree_root_node")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial Node TreeRootNode(nint tree);

    [LibraryImport(Core, EntryPoint = "ts_tree_cursor_new")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial TreeCursor CursorNew(Node node);

    [LibraryImport(Core, EntryPoint = "ts_tree_cursor_delete")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void CursorDelete(TreeCursor* cursor);

    [LibraryImport(Core, EntryPoint = "ts_tree_cursor_current_node")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial Node CursorCurrentNode(TreeCursor* cursor);

    [LibraryImport(Core, EntryPoint = "ts_tree_cursor_current_field_id")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial ushort CursorCurrentFieldId(TreeCursor* cursor);

    [LibraryImport(Core, EntryPoint = "ts_tree_cursor_goto_first_child")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool CursorGotoFirstChild(TreeCursor* cursor);

    [LibraryImport(Core, EntryPoint = "ts_tree_cursor_goto_next_sibling")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool CursorGotoNextSibling(TreeCursor* cursor);

    [LibraryImport(Core, EntryPoint = "ts_tree_cursor_goto_parent")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool CursorGotoParent(TreeCursor* cursor);

    [LibraryImport(Core, EntryPoint = "ts_node_symbol")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial ushort NodeSymbol(Node node);

    [LibraryImport(Core, EntryPoint = "ts_node_start_byte")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint NodeStartByte(Node node);

    [LibraryImport(Core, EntryPoint = "ts_node_end_byte")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint NodeEndByte(Node node);

    [LibraryImport(Core, EntryPoint = "ts_node_is_named")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool NodeIsNamed(Node node);

    [LibraryImport(Core, EntryPoint = "ts_node_has_error")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool NodeHasError(Node node);
}
