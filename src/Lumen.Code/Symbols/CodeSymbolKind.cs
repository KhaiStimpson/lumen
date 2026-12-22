namespace Lumen.Code.Symbols;

/// <summary>A symbol's kind, for icons and wording.</summary>
public enum CodeSymbolKind
{
    Unknown,
    Namespace,
    Class,
    Struct,
    Interface,
    Enum,
    Record,
    RecordStruct,
    Delegate,
    Method,
    Constructor,
    Destructor,
    Property,
    Indexer,
    Field,
    Constant,
    Event,
    EnumMember,
    Local,
    Parameter,
    TypeParameter,
    Operator,
    LocalFunction,
    Label,
    RangeVariable,

    /// <summary>A file a link goes to (a partial view, a script, a stylesheet, a layout).</summary>
    File,

    /// <summary>An element of a view (its <c>id</c>), or a tag that uses a tag helper.</summary>
    Element,

    /// <summary>A stylesheet rule, class selector, variable or mixin.</summary>
    StyleRule,

    /// <summary>A Razor <c>@section</c>.</summary>
    Section,

    /// <summary>A TypeScript <c>type</c>.</summary>
    TypeAlias,
}
