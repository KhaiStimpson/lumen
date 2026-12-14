using System.Text;
using System.Text.RegularExpressions;

namespace Lumen.App.Markdown;

/// <summary>
/// The subset of Markdown that pull request descriptions and review comments use. Anyone can write those, so every
/// pattern runs in time linear in the text, and each has a timeout that falls back to plain text.
/// </summary>
public static partial class MarkdownParser
{
    internal const int TimeoutMilliseconds = 1000;

    public static IReadOnlyList<MarkdownBlock> Parse(string? markdown)
    {
        string text = markdown ?? "";
        try
        {
            return Blocks(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return text.Trim().Length == 0 ? [] : [new ParagraphBlock(text.Trim())];
        }
    }

    private static List<MarkdownBlock> Blocks(string markdown)
    {
        List<MarkdownBlock> blocks = new();
        string[] lines = WithoutHtml(markdown).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        StringBuilder paragraph = new();

        void FlushParagraph()
        {
            if (paragraph.Length > 0)
            {
                blocks.Add(new ParagraphBlock(paragraph.ToString().Trim()));
                paragraph.Clear();
            }
        }

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.TrimStart();

            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                FlushParagraph();
                string fence = trimmed[..3];
                string language = trimmed[3..].Trim();
                List<string> code = new();
                for (i++; i < lines.Length && !lines[i].TrimStart().StartsWith(fence, StringComparison.Ordinal); i++)
                {
                    code.Add(lines[i]);
                }

                blocks.Add(new CodeBlock(language, string.Join('\n', code)));
                continue;
            }

            if (trimmed.Length == 0)
            {
                FlushParagraph();
                continue;
            }

            if (Heading().Match(trimmed) is { Success: true } heading)
            {
                FlushParagraph();
                blocks.Add(new HeadingBlock(heading.Groups[1].Length, heading.Groups[2].Value.Trim()));
                continue;
            }

            if (Rule().IsMatch(trimmed))
            {
                FlushParagraph();
                blocks.Add(new RuleBlock());
                continue;
            }

            if (trimmed.StartsWith('>'))
            {
                FlushParagraph();
                List<string> quote = new();
                for (; i < lines.Length && lines[i].TrimStart().StartsWith('>'); i++)
                {
                    quote.Add(lines[i].TrimStart()[1..].TrimStart());
                }

                i--;
                blocks.Add(new QuoteBlock(string.Join(' ', quote)));
                continue;
            }

            if (ListItem().Match(line) is { Success: true } first)
            {
                FlushParagraph();
                bool ordered = char.IsDigit(first.Groups[2].Value[0]);
                List<StringBuilder> items = new();
                List<bool?> checks = new();
                for (; i < lines.Length; i++)
                {
                    if (ListItem().Match(lines[i]) is { Success: true } item && char.IsDigit(item.Groups[2].Value[0]) == ordered)
                    {
                        string text = item.Groups[3].Value;
                        bool? check = null;
                        if (TaskBox().Match(text) is { Success: true } box)
                        {
                            check = box.Groups[1].Value is "x" or "X";
                            text = text[box.Length..];
                        }

                        items.Add(new StringBuilder(text.Trim()));
                        checks.Add(check);
                    }
                    else if (lines[i].StartsWith("  ", StringComparison.Ordinal) && lines[i].Trim().Length > 0 && items.Count > 0)
                    {
                        items[^1].Append(' ').Append(lines[i].Trim());
                    }
                    else
                    {
                        break;
                    }
                }

                i--;
                blocks.Add(new ListBlock(ordered, [.. items.Select(item => item.ToString())], checks));
                continue;
            }

            paragraph.Append(paragraph.Length == 0 ? "" : " ").Append(line.Trim());
        }

        FlushParagraph();
        return blocks;
    }

    /// <summary>Splits inline Markdown into styled runs: <c>**bold**</c>, <c>*italic*</c>, <c>`code`</c>, links.</summary>
    public static IReadOnlyList<(string Text, bool Bold, bool Italic, bool Code, string? Link)> Inlines(string text)
    {
        try
        {
            return Runs(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return text.Length == 0 ? [] : [(text, false, false, false, null)];
        }
    }

    private static List<(string Text, bool Bold, bool Italic, bool Code, string? Link)> Runs(string text)
    {
        List<(string Text, bool Bold, bool Italic, bool Code, string? Link)> runs = [];
        int position = 0;
        foreach (Match match in InlinePattern().Matches(text))
        {
            if (match.Index > position)
            {
                runs.Add((text[position..match.Index], false, false, false, null));
            }

            if (match.Groups["code"].Success)
            {
                runs.Add((match.Groups["code"].Value, false, false, true, null));
            }
            else if (match.Groups["bold"].Success)
            {
                runs.Add((match.Groups["bold"].Value, true, false, false, null));
            }
            else if (match.Groups["italic"].Success)
            {
                runs.Add((match.Groups["italic"].Value, false, true, false, null));
            }
            else if (match.Groups["label"].Success)
            {
                runs.Add((match.Groups["label"].Value, false, false, false, match.Groups["url"].Value));
            }
            else
            {
                runs.Add((match.Value, false, false, false, match.Value));
            }

            position = match.Index + match.Length;
        }

        if (position < text.Length)
        {
            runs.Add((text[position..], false, false, false, null));
        }

        return runs;
    }

    /// <summary>The text of the first <c>```suggestion</c> block, if the comment has one.</summary>
    public static string? Suggestion(string? markdown) =>
        Parse(markdown).OfType<CodeBlock>().FirstOrDefault(c => c.Language == "suggestion")?.Code;

    /// <summary>
    /// GitHub renders the HTML that bots and templates put in comments; this parser doesn't. Outside code fences, drop
    /// what GitHub hides (comments, images) and keep the text inside other tags, links as Markdown links.
    /// </summary>
    internal static string WithoutHtml(string markdown)
    {
        if (!markdown.Contains('<', StringComparison.Ordinal))
        {
            return markdown;
        }

        try
        {
            return HtmlStripped(markdown);
        }
        catch (RegexMatchTimeoutException)
        {
            return markdown;
        }
    }

    private static string HtmlStripped(string markdown)
    {
        // Split keeps the captured fenced blocks at the odd indexes.
        string[] parts = FencedCode().Split(markdown);
        for (int i = 0; i < parts.Length; i += 2)
        {
            string text = HtmlComment().Replace(parts[i], "");
            text = HtmlMedia().Replace(text, "");
            text = HtmlLink().Replace(text, m => $"[{m.Groups["text"].Value.Trim()}]({m.Groups["url"].Value})");
            text = HtmlBreak().Replace(text, "\n");
            parts[i] = HtmlTag().Replace(text, "");
        }

        return string.Concat(parts);
    }

    [GeneratedRegex(@"(^[ \t]*(?:```|~~~)[\s\S]*?^[ \t]*(?:```|~~~)[^\n]*$)", RegexOptions.Multiline, TimeoutMilliseconds)]
    private static partial Regex FencedCode();

    [GeneratedRegex(@"<!--[\s\S]*?(?:-->|$(?![\s\S]))", RegexOptions.None, TimeoutMilliseconds)]
    private static partial Regex HtmlComment();

    // The three tag patterns would scan to the end of the text from every unclosed "<a", "<p" or "<picture" (quadratic);
    // the non-backtracking engine finds all matches in one linear pass.
    [GeneratedRegex(@"<picture\b[\s\S]*?</picture>|<(?:img|source)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, TimeoutMilliseconds)]
    private static partial Regex HtmlMedia();

    [GeneratedRegex(@"<a\b[^>]*\bhref=""(?<url>[^""]+)""[^>]*>(?<text>[\s\S]*?)</a>", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, TimeoutMilliseconds)]
    private static partial Regex HtmlLink();

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase, TimeoutMilliseconds)]
    private static partial Regex HtmlBreak();

    [GeneratedRegex(@"</?(?:details|summary|sub|sup|dl|dd|dt|ol|ul|li|p|div|span|b|i|strong|em|code|kbd|table|thead|tbody|tr|td|th|h[1-6]|blockquote|a)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, TimeoutMilliseconds)]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"^(#{1,6})\s+(.*)$", RegexOptions.None, TimeoutMilliseconds)]
    private static partial Regex Heading();

    [GeneratedRegex(@"^(\*\s*\*\s*\*[\s*]*|-\s*-\s*-[\s-]*|_\s*_\s*_[\s_]*)$", RegexOptions.None, TimeoutMilliseconds)]
    private static partial Regex Rule();

    [GeneratedRegex(@"^(\s*)([-*+]|\d+[.)])\s+(.*)$", RegexOptions.None, TimeoutMilliseconds)]
    private static partial Regex ListItem();

    [GeneratedRegex(@"^\[([ xX])\]\s+", RegexOptions.None, TimeoutMilliseconds)]
    private static partial Regex TaskBox();

    // A link's label and address stop at the next "[", where the next link could start: otherwise every unclosed "[" scans
    // to the end of the text (quadratic).
    [GeneratedRegex(@"`(?<code>[^`]+)`|\*\*(?<bold>[^*]+)\*\*|__(?<bold>[^_]+)__|(?<![\w*])\*(?<italic>[^*\s][^*]*)\*(?![\w*])|(?<![\w_])_(?<italic>[^_\s][^_]*)_(?![\w_])|\[(?<label>[^\[\]]{1,1000})\]\((?<url>[^)\[\s]{1,2048})\)|https?://[^\s)]+", RegexOptions.None, TimeoutMilliseconds)]
    private static partial Regex InlinePattern();
}
