namespace Lumen.App.Diff.Symbols;

/// <summary>Roslyn classification names to the <c>Code.Syntax.*</c> tokens in Theme/Tokens.axaml.</summary>
public static class SyntaxToken
{
    public const string Text = "Gauge.SynText";
    public const string Keyword = "Gauge.SynKeyword";
    public const string Control = "Gauge.SynControl";
    public const string Type = "Gauge.SynType";
    public const string Struct = "Gauge.SynStruct";
    public const string Interface = "Gauge.SynInterface";
    public const string Enum = "Gauge.SynEnum";
    public const string TypeParameter = "Gauge.SynTypeParam";
    public const string Method = "Gauge.SynMethod";
    public const string Property = "Gauge.SynProperty";
    public const string Field = "Gauge.SynField";
    public const string Constant = "Gauge.SynConstant";
    public const string EnumMember = "Gauge.SynEnumMember";
    public const string Event = "Gauge.SynEvent";
    public const string Local = "Gauge.SynLocal";
    public const string Parameter = "Gauge.SynParam";
    public const string Namespace = "Gauge.SynNamespace";
    public const string Literal = "Gauge.SynString";
    public const string Number = "Gauge.SynNumber";
    public const string Comment = "Gauge.SynComment";
    public const string XmlDocTag = "Gauge.SynDocTag";
    public const string Excluded = "Gauge.SynExcluded";
    public const string Label = "Gauge.SynLabel";
    public const string Punctuation = "Gauge.SynPunct";

    /// <summary>The token for a Roslyn <c>ClassificationTypeNames</c> value, or null to leave the run plain.</summary>
    public static string? For(string classification) => classification switch
    {
        "keyword" or "preprocessor keyword" => Keyword,
        "keyword - control" => Control,
        "class name" or "record class name" or "delegate name" => Type,
        "struct name" or "record struct name" => Struct,
        "interface name" => Interface,
        "enum name" => Enum,
        "type parameter name" => TypeParameter,
        "method name" or "extension method name" => Method,
        "property name" => Property,
        "field name" => Field,
        "constant name" => Constant,
        "enum member name" => EnumMember,
        "event name" => Event,
        "local name" => Local,
        "parameter name" => Parameter,
        "namespace name" => Namespace,
        "label name" => Label,
        "number" => Number,
        "comment" or "xml doc comment - text" => Comment,
        "excluded code" => Excluded,
        "operator" or "punctuation" or "operator - overloaded" => Punctuation,
        _ when classification.StartsWith("string", StringComparison.Ordinal) => Literal,
        _ when classification.StartsWith("xml doc comment", StringComparison.Ordinal) => XmlDocTag,
        _ when classification.StartsWith("regex", StringComparison.Ordinal) || classification.StartsWith("json", StringComparison.Ordinal) => Literal,
        _ => null,
    };

    /// <summary>The token for a symbol kind, for names written outside the code (the hover card's signature).</summary>
    public static string For(Contracts.CodeSymbolKind kind) => kind switch
    {
        Contracts.CodeSymbolKind.Class or Contracts.CodeSymbolKind.Record or Contracts.CodeSymbolKind.Delegate => Type,
        Contracts.CodeSymbolKind.Struct or Contracts.CodeSymbolKind.RecordStruct => Struct,
        Contracts.CodeSymbolKind.Interface or Contracts.CodeSymbolKind.TypeAlias => Interface,
        Contracts.CodeSymbolKind.Enum => Enum,
        Contracts.CodeSymbolKind.TypeParameter => TypeParameter,
        Contracts.CodeSymbolKind.Method or Contracts.CodeSymbolKind.Constructor or Contracts.CodeSymbolKind.LocalFunction
            or Contracts.CodeSymbolKind.Operator or Contracts.CodeSymbolKind.Destructor => Method,
        Contracts.CodeSymbolKind.Property or Contracts.CodeSymbolKind.Indexer => Property,
        Contracts.CodeSymbolKind.Field => Field,
        Contracts.CodeSymbolKind.Constant => Constant,
        Contracts.CodeSymbolKind.EnumMember => EnumMember,
        Contracts.CodeSymbolKind.Event => Event,
        Contracts.CodeSymbolKind.Local or Contracts.CodeSymbolKind.RangeVariable => Local,
        Contracts.CodeSymbolKind.Parameter => Parameter,
        Contracts.CodeSymbolKind.Namespace => Namespace,
        _ => Text,
    };
}
