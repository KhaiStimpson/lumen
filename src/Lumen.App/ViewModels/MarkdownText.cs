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

        try
        {
            string text = LinkPattern().Replace(Lumen.App.Markdown.MarkdownParser.WithoutHtml(markdown), "$1");
            text = EmphasisPattern().Replace(text, "$2");
            text = text.Replace("`", "", StringComparison.Ordinal);
            return ListPattern().Replace(text, "• ");
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            return markdown;
        }
    }

    // A link stops at the next "[", where the next one could start, so unclosed brackets don't each scan to the end.

    [System.Text.RegularExpressions.GeneratedRegex(@"!?\[([^\[\]]*)\]\([^)\[]*\)", System.Text.RegularExpressions.RegexOptions.None, Lumen.App.Markdown.MarkdownParser.TimeoutMilliseconds)]
    private static partial System.Text.RegularExpressions.Regex LinkPattern();

    [System.Text.RegularExpressions.GeneratedRegex(@"(\*\*|__)(.+?)\1", System.Text.RegularExpressions.RegexOptions.None, Lumen.App.Markdown.MarkdownParser.TimeoutMilliseconds)]
    private static partial System.Text.RegularExpressions.Regex EmphasisPattern();

    [System.Text.RegularExpressions.GeneratedRegex(@"(?m)^[ \t]*[-*+][ \t]+", System.Text.RegularExpressions.RegexOptions.None, Lumen.App.Markdown.MarkdownParser.TimeoutMilliseconds)]
    private static partial System.Text.RegularExpressions.Regex ListPattern();
}
