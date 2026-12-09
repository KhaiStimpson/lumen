namespace Lumen.App.Diff.Symbols;

/// <summary>Roslyn classification names to the <c>Code.Syntax.*</c> tokens in Theme/Tokens.axaml.</summary>
public static class SyntaxToken
{
    public const string Text = "Code.Syntax.Text";
    public const string Keyword = "Code.Syntax.Keyword";
    public const string Control = "Code.Syntax.Control";
    public const string Type = "Code.Syntax.Type";
    public const string Struct = "Code.Syntax.Struct";
    public const string Interface = "Code.Syntax.Interface";
    public const string Enum = "Code.Syntax.Enum";
    public const string TypeParameter = "Code.Syntax.TypeParameter";
    public const string Method = "Code.Syntax.Method";
    public const string Property = "Code.Syntax.Property";
    public const string Field = "Code.Syntax.Field";
    public const string Constant = "Code.Syntax.Constant";
    public const string EnumMember = "Code.Syntax.EnumMember";
    public const string Event = "Code.Syntax.Event";
    public const string Local = "Code.Syntax.Local";
    public const string Parameter = "Code.Syntax.Parameter";
    public const string Namespace = "Code.Syntax.Namespace";
    public const string Literal = "Code.Syntax.String";
    public const string Number = "Code.Syntax.Number";
    public const string Comment = "Code.Syntax.Comment";
    public const string XmlDocTag = "Code.Syntax.XmlDocTag";
    public const string Excluded = "Code.Syntax.Excluded";
    public const string Label = "Code.Syntax.Label";
    public const string Punctuation = "Code.Syntax.Punctuation";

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
        Contracts.CodeSymbolKind.Interface => Interface,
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
