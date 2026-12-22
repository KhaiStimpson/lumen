using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>Kinds in words for the outline and the symbol search.</summary>
public static class OutlineKinds
{
    public static string Label(CodeSymbolKind kind) => kind switch
    {
        CodeSymbolKind.Class => "class",
        CodeSymbolKind.Struct => "struct",
        CodeSymbolKind.Interface => "interface",
        CodeSymbolKind.Enum => "enum",
        CodeSymbolKind.Record => "record",
        CodeSymbolKind.RecordStruct => "record struct",
        CodeSymbolKind.Delegate => "delegate",
        CodeSymbolKind.Method => "method",
        CodeSymbolKind.Constructor => "constructor",
        CodeSymbolKind.Destructor => "finalizer",
        CodeSymbolKind.Property => "property",
        CodeSymbolKind.Indexer => "indexer",
        CodeSymbolKind.Field => "field",
        CodeSymbolKind.Constant => "constant",
        CodeSymbolKind.Event => "event",
        CodeSymbolKind.EnumMember => "enum member",
        CodeSymbolKind.Operator => "operator",
        CodeSymbolKind.LocalFunction => "local function",
        CodeSymbolKind.File => "file",
        CodeSymbolKind.Element => "element",
        CodeSymbolKind.StyleRule => "rule",
        CodeSymbolKind.Section => "section",
        CodeSymbolKind.Namespace => "namespace",
        CodeSymbolKind.TypeAlias => "type",
        _ => "symbol",
    };
}
