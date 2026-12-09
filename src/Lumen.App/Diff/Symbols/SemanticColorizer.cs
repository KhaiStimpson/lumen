using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Lumen.Contracts;

namespace Lumen.App.Diff.Symbols;

/// <summary>
/// Semantic colours: where the engine classified a row's side, its colours replace
/// TextMate's on that row (every character is repainted, so no TextMate colour survives underneath); rows whose side
/// has no classifications keep TextMate. Runs after TextMate's transformer, so arriving classifications only recolour
/// the text already on screen: nothing is re-laid out.
/// </summary>
internal sealed class SemanticColorizer(DiffEditor owner) : DocumentColorizingTransformer
{
    protected override void ColorizeLine(DocumentLine line)
    {
        if (line.Length == 0 || owner.Symbols is not { IsEmpty: false } symbols || owner.Diff is not { } diff || symbols.Path != diff.Path)
        {
            return;
        }

        if (DiffEditor.ToFilePosition(diff, new DocumentPosition(line.LineNumber, 0)) is not { } position || !symbols.IsReady(position.Side))
        {
            return;
        }

        // Only C# is classified token by token. A view has classifications for its C# alone and a script or stylesheet
        // has none (their answers carry links, an outline and folds), so there TextMate stays and the C# is laid over it.
        if (symbols.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            IBrush plain = owner.Brush(SyntaxToken.Text);
            ChangeLinePart(line.Offset, line.EndOffset, element =>
            {
                element.TextRunProperties.SetForegroundBrush(plain);
                Typeface typeface = element.TextRunProperties.Typeface;
                element.TextRunProperties.SetTypeface(new Typeface(typeface.FontFamily));
            });
        }

        foreach (ClassifiedSpan span in symbols.ClassificationsOn(position.Side, position.Line))
        {
            if (SyntaxToken.For(span.Classification) is not { } key || span.Column >= line.Length)
            {
                continue;
            }

            int start = line.Offset + span.Column;
            int end = Math.Min(line.EndOffset, start + span.Length);
            IBrush brush = owner.Brush(key);
            bool italic = key == SyntaxToken.Excluded;
            ChangeLinePart(start, end, element =>
            {
                element.TextRunProperties.SetForegroundBrush(brush);
                if (italic)
                {
                    element.TextRunProperties.SetTypeface(new Typeface(element.TextRunProperties.Typeface.FontFamily, FontStyle.Italic));
                }
            });
        }
    }
}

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
