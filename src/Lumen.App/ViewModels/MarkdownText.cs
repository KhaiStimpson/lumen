namespace Lumen.App.ViewModels;

/// <summary>Markdown read as plain text, for previews too small to render it: no backticks, emphasis or link syntax.</summary>
public static partial class MarkdownText
{
    public static string Plain(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown))
        {
            return "";
        }

        string text = LinkPattern().Replace(Lumen.App.Markdown.MarkdownParser.WithoutHtml(markdown), "$1");
        text = EmphasisPattern().Replace(text, "$2");
        text = text.Replace("`", "", StringComparison.Ordinal);
        return ListPattern().Replace(text, "• ");
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"!?\[([^\]]*)\]\([^)]*\)")]
    private static partial System.Text.RegularExpressions.Regex LinkPattern();

    [System.Text.RegularExpressions.GeneratedRegex(@"(\*\*|__)(.+?)\1")]
    private static partial System.Text.RegularExpressions.Regex EmphasisPattern();

    [System.Text.RegularExpressions.GeneratedRegex(@"(?m)^[ \t]*[-*+][ \t]+")]
    private static partial System.Text.RegularExpressions.Regex ListPattern();
}
