using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using TextMateSharp.Grammars;
using TextMateSharp.Internal.Themes.Reader;

namespace Lumen.App.Diff;

/// <summary>
/// TextMate syntax highlighting coloured by the Gauge syn-* tokens (gauge-design-kit PLATFORMS.md, Code colours).
/// The theme is built from the current variant's resources, and rebuilt when the variant changes.
/// </summary>
public static class SyntaxThemes
{
    // The registry supplies the grammars; its own theme is replaced before anything is drawn.
    private static readonly RegistryOptions Registry = new(ThemeName.Light);

    // TextMate scopes onto syn-* roles; a longer scope wins over a shorter one.
    private static readonly (string Scopes, string Role, bool Italic)[] Rules =
    [
        ("comment, punctuation.definition.comment", "SynComment", true),
        ("comment.block.documentation, storage.type.class.jsdoc", "SynDocTag", false),
        ("string, constant.character, punctuation.definition.string", "SynString", false),
        ("constant.numeric", "SynNumber", false),
        ("keyword, storage, storage.type, storage.modifier, constant.language, entity.name.tag, support.type.primitive", "SynKeyword", false),
        ("keyword.control", "SynControl", false),
        ("keyword.operator", "SynOperator", false),
        ("punctuation", "SynPunct", false),
        ("entity.name.type, entity.name.class, support.type, support.class", "SynType", false),
        ("entity.name.type.struct", "SynStruct", false),
        ("entity.name.type.interface", "SynInterface", false),
        ("entity.name.type.enum", "SynEnum", false),
        ("entity.name.type.type-parameter", "SynTypeParam", false),
        ("entity.name.function, support.function", "SynMethod", false),
        ("variable, variable.other.readwrite", "SynLocal", false),
        ("variable.parameter", "SynParam", false),
        ("variable.other.property, support.variable.property, entity.other.attribute-name", "SynProperty", false),
        ("variable.other.constant", "SynConstant", false),
        ("variable.other.enummember", "SynEnumMember", false),
        ("entity.name.namespace", "SynNamespace", false),
        ("entity.name.label", "SynLabel", false),
    ];

    public static TextMate.Installation Install(TextEditor editor, string? path)
    {
        TextMate.Installation installation = editor.InstallTextMate(Registry);
        Apply(installation, editor);
        SetLanguage(installation, path);

        editor.ActualThemeVariantChanged += (_, _) => Apply(installation, editor);
        return installation;
    }

    public static void SetLanguage(TextMate.Installation installation, string? path)
    {
        string extension = Path.GetExtension(path ?? "");
        Language? language = string.IsNullOrEmpty(extension) ? null : Registry.GetLanguageByExtension(extension);
        installation.SetGrammar(language is null ? null : Registry.GetScopeByLanguageId(language.Id));
    }

    private static void Apply(TextMate.Installation installation, TextEditor editor)
    {
        using MemoryStream json = new(Encoding.UTF8.GetBytes(ThemeJson(editor, editor.ActualThemeVariant)));
        using StreamReader reader = new(json);
        installation.SetTheme(ThemeReader.ReadThemeSync(reader));
    }

    /// <summary>A VS Code-style theme: the default foreground is syn-text and the background is left to the pane.</summary>
    internal static string ThemeJson(StyledElement element, ThemeVariant variant)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("name", "Gauge");
            writer.WriteStartObject("colors");
            writer.WriteString("editor.foreground", Hex(element, variant, "SynText"));
            writer.WriteEndObject();
            writer.WriteStartArray("tokenColors");
            writer.WriteStartObject();
            writer.WriteStartObject("settings");
            writer.WriteString("foreground", Hex(element, variant, "SynText"));
            writer.WriteEndObject();
            writer.WriteEndObject();
            foreach ((string scopes, string role, bool italic) in Rules)
            {
                writer.WriteStartObject();
                writer.WriteString("scope", scopes);
                writer.WriteStartObject("settings");
                writer.WriteString("foreground", Hex(element, variant, role));
                if (italic)
                {
                    writer.WriteString("fontStyle", "italic");
                }

                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string Hex(StyledElement element, ThemeVariant variant, string role)
    {
        Color color = element.TryFindResource($"Gauge.{role}.Color", variant, out object? value) && value is Color found ? found : default;
        return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }
}
